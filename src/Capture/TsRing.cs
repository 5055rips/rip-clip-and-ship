namespace RipClipShip.Capture;

public interface IClipBuffer
{
    double DurationSeconds { get; }
    void Append(ReadOnlySpan<byte> data);
    byte[] Snapshot();
}

// MPEG-TS ring. One segment is one GOP. Capture asks for a keyframe every second,
// and the muxer marks that packet with random_access_indicator.
public sealed class TsRing : IClipBuffer
{
    public const int PacketSize = 188;

    private readonly object _gate = new();
    private readonly double _seconds;
    private readonly long _maxBytes;
    private readonly List<Segment> _closed = [];
    private Segment _current = new();
    private byte[] _pending = new byte[1024 * 1024];
    private int _pendingLen;
    private int _videoPid = -1;
    private int _pmtPid = -1;
    private byte[]? _pat;
    private byte[]? _pmt;

    public TsRing(double seconds, long maxBytes)
    {
        _seconds = Math.Max(1, seconds);
        _maxBytes = Math.Max(PacketSize * 32, maxBytes);
    }

    public double DurationSeconds
    {
        get
        {
            lock (_gate)
                return SpanSeconds();
        }
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;
        lock (_gate)
        {
            EnsurePending(data.Length);
            data.CopyTo(_pending.AsSpan(_pendingLen));
            _pendingLen += data.Length;
            var offset = 0;
            while (_pendingLen - offset >= PacketSize)
            {
                if (_pending[offset] != 0x47)
                {
                    offset++;
                    continue;
                }

                var packet = new byte[PacketSize];
                Buffer.BlockCopy(_pending, offset, packet, 0, PacketSize);
                Consume(packet);
                offset += PacketSize;
            }

            if (offset > 0)
            {
                Buffer.BlockCopy(_pending, offset, _pending, 0, _pendingLen - offset);
                _pendingLen -= offset;
            }

            if (_pendingLen > 1024 * 1024)
                _pendingLen = 0;
            Trim();
        }
    }

    public byte[] Snapshot()
    {
        lock (_gate)
        {
            var parts = new List<byte[]>();
            if (_closed.Count == 0 && _current.Packets.Count == 0)
                return [];
            var first = _closed.Count > 0 ? _closed[0] : _current;
            if (first.Packets.Count == 0 || Pid(first.Packets[0]) != 0)
            {
                if (_pat != null)
                    parts.Add(_pat);
                if (_pmt != null)
                    parts.Add(_pmt);
            }

            foreach (var segment in _closed)
                parts.AddRange(segment.Packets);
            parts.AddRange(_current.Packets);
            var total = parts.Sum(p => p.Length);
            var output = new byte[total];
            var at = 0;
            foreach (var part in parts)
            {
                Buffer.BlockCopy(part, 0, output, at, part.Length);
                at += part.Length;
            }

            return output;
        }
    }

    private void Consume(byte[] packet)
    {
        var pid = Pid(packet);
        var payloadStart = (packet[1] & 0x40) != 0;

        if (pid == 0 && payloadStart)
        {
            _pat = packet;
            var psi = Payload(packet, psi: true);
            if (TryProgramMapPid(psi, out var pmt))
                _pmtPid = pmt;
        }
        else if (_pmtPid >= 0 && pid == _pmtPid && payloadStart)
        {
            _pmt = packet;
            var psi = Payload(packet, psi: true);
            if (TryVideoPid(psi, out var video))
                _videoPid = video;
        }

        var keyframe = _videoPid >= 0 && pid == _videoPid && RandomAccess(packet);
        if (keyframe && _current.Packets.Count > 0)
        {
            _closed.Add(_current);
            _current = new Segment();
            if (_pat != null)
                _current.Packets.Add(_pat);
            if (_pmt != null)
                _current.Packets.Add(_pmt);
        }

        if (_current.StartPts < 0 && pid == _videoPid && payloadStart)
        {
            var pts = ReadPts(Payload(packet, psi: false));
            if (pts >= 0)
                _current.StartPts = pts;
        }

        _current.Packets.Add(packet);
    }

    private void Trim()
    {
        while (_closed.Count > 0 && (ByteCount() > _maxBytes || SpanSeconds() > _seconds))
            _closed.RemoveAt(0);
    }

    private long ByteCount()
    {
        long bytes = (long)_current.Packets.Count * PacketSize;
        foreach (var segment in _closed)
            bytes += (long)segment.Packets.Count * PacketSize;
        return bytes;
    }

    private double SpanSeconds()
    {
        long first = -1;
        long last = -1;
        foreach (var segment in _closed)
            Note(segment, ref first, ref last);
        Note(_current, ref first, ref last);
        if (first >= 0 && last > first)
            return (last - first) / 90000d;
        return _closed.Count;
    }

    private static void Note(Segment segment, ref long first, ref long last)
    {
        if (segment.StartPts < 0)
            return;
        if (first < 0)
            first = segment.StartPts;
        last = segment.StartPts;
    }

    private void EnsurePending(int incoming)
    {
        if (_pendingLen + incoming <= _pending.Length)
            return;
        var grown = new byte[Math.Max(_pending.Length * 2, _pendingLen + incoming)];
        Buffer.BlockCopy(_pending, 0, grown, 0, _pendingLen);
        _pending = grown;
    }

    public static int Pid(byte[] packet) =>
        ((packet[1] & 0x1F) << 8) | packet[2];

    private static bool RandomAccess(byte[] packet)
    {
        var afc = (packet[3] >> 4) & 0x3;
        if (afc != 2 && afc != 3)
            return false;
        if (packet[4] == 0)
            return false;
        return (packet[5] & 0x40) != 0;
    }

    private static ReadOnlySpan<byte> Payload(byte[] packet, bool psi)
    {
        var afc = (packet[3] >> 4) & 0x3;
        var offset = 4;
        if (afc == 2 || afc == 3)
            offset += 1 + packet[4];
        if (afc == 2 || offset >= packet.Length)
            return ReadOnlySpan<byte>.Empty;
        // PAT and PMT carry a pointer field. A video PES starts at the payload.
        if (psi && (packet[1] & 0x40) != 0)
        {
            var pointer = packet[offset];
            offset += 1 + pointer;
        }

        if (offset >= packet.Length)
            return ReadOnlySpan<byte>.Empty;
        return packet.AsSpan(offset);
    }

    private static bool TryProgramMapPid(ReadOnlySpan<byte> payload, out int pid)
    {
        pid = -1;
        if (payload.Length < 12 || payload[0] != 0x00)
            return false;
        var sectionLength = ((payload[1] & 0x0F) << 8) | payload[2];
        var end = Math.Min(payload.Length, 3 + sectionLength - 4);
        for (var i = 8; i + 4 <= end; i += 4)
        {
            var program = (payload[i] << 8) | payload[i + 1];
            var mapPid = ((payload[i + 2] & 0x1F) << 8) | payload[i + 3];
            if (program != 0)
            {
                pid = mapPid;
                return true;
            }
        }

        return false;
    }

    private static bool TryVideoPid(ReadOnlySpan<byte> payload, out int pid)
    {
        pid = -1;
        if (payload.Length < 16 || payload[0] != 0x02)
            return false;
        var sectionLength = ((payload[1] & 0x0F) << 8) | payload[2];
        var end = Math.Min(payload.Length, 3 + sectionLength - 4);
        var infoLength = ((payload[10] & 0x0F) << 8) | payload[11];
        var i = 12 + infoLength;
        while (i + 5 <= end && i + 5 <= payload.Length)
        {
            var type = payload[i];
            var streamPid = ((payload[i + 1] & 0x1F) << 8) | payload[i + 2];
            var esLength = ((payload[i + 3] & 0x0F) << 8) | payload[i + 4];
            if (type is 0x1B or 0x24)
            {
                pid = streamPid;
                return true;
            }

            i += 5 + esLength;
        }

        return false;
    }

    // PES, not PSI. Pointer-field skipping above is only correct for PAT/PMT.
    // Video PTS is read from the PES that starts at the payload unit.
    private static long ReadPts(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 14 || payload[0] != 0 || payload[1] != 0 || payload[2] != 1)
            return -1;
        if ((payload[7] & 0x80) == 0)
            return -1;
        return ((long)(payload[9] & 0x0E) << 29)
            | ((long)payload[10] << 22)
            | ((long)(payload[11] & 0xFE) << 14)
            | ((long)payload[12] << 7)
            | ((long)(payload[13] & 0xFE) >> 1);
    }

    private sealed class Segment
    {
        public List<byte[]> Packets { get; } = [];
        public long StartPts { get; set; } = -1;
    }
}

namespace RipClipShip.Capture;

// MPEG-TS ring. One segment is one GOP. Capture asks for a keyframe every second,
// and the muxer marks that packet with random_access_indicator.
public sealed class TsRing : IClipBuffer
{
    public const int PacketSize = 188;

    private readonly object _gate = new();
    private readonly ReplayBuffer _replay;
    private readonly byte[] _pending = new byte[PacketSize];
    private int _pendingLen;
    private int _videoPid = -1;
    private int _pmtPid = -1;
    private long _lastPts = -1;
    private long _wrap;
    private byte[]? _pat;
    private byte[]? _pmt;

    public TsRing(double seconds, long maxBytes)
    {
        _replay = new ReplayBuffer(Math.Max(1, seconds), Math.Max(PacketSize * 32, maxBytes));
    }

    internal ReplayMemory Memory { get { lock (_gate) return _replay.Memory; } }

    public double DurationSeconds
    {
        get
        {
            lock (_gate)
                return _replay.DurationSeconds;
        }
    }

    public double LatestSeconds
    {
        get
        {
            lock (_gate)
                return _replay.LatestSeconds;
        }
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;
        lock (_gate)
        {
            if (_pendingLen != 0)
            {
                var take = Math.Min(data.Length, PacketSize - _pendingLen);
                data[..take].CopyTo(_pending.AsSpan(_pendingLen));
                data = data[take..];
                _pendingLen += take;
                if (_pendingLen < PacketSize)
                    return;
                Consume(_pending);
                _pendingLen = 0;
            }
            while (!data.IsEmpty)
            {
                var sync = data.IndexOf((byte)0x47);
                if (sync < 0)
                    return;
                data = data[sync..];
                if (data.Length < PacketSize)
                {
                    data.CopyTo(_pending);
                    _pendingLen = data.Length;
                    return;
                }
                Consume(data[..PacketSize]);
                data = data[PacketSize..];
            }
        }
    }

    public ClipSnapshot Snapshot(double throughSeconds = double.PositiveInfinity)
    {
        lock (_gate)
            return _replay.Snapshot(throughSeconds, _pat != null && _pmt != null ? [_pat.ToArray(), _pmt.ToArray()] : null);
    }

    private void Consume(ReadOnlySpan<byte> packet)
    {
        var pid = Pid(packet);
        var payloadStart = (packet[1] & 0x40) != 0;

        if (pid == 0 && payloadStart)
        {
            _pat ??= new byte[PacketSize];
            packet.CopyTo(_pat);
            var psi = Payload(packet, psi: true);
            if (TryProgramMapPid(psi, out var pmt))
                _pmtPid = pmt;
        }
        else if (_pmtPid >= 0 && pid == _pmtPid && payloadStart)
        {
            _pmt ??= new byte[PacketSize];
            packet.CopyTo(_pmt);
            var psi = Payload(packet, psi: true);
            if (TryVideoPid(psi, out var video))
                _videoPid = video;
        }

        if (pid == _videoPid && payloadStart)
        {
            // The next PES confirms all packets of the previous picture arrived.
            _replay.CompleteVideo();
            var pts = ReadPts(Payload(packet, psi: false));
            if (pts >= 0)
            {
                if (_lastPts - pts > (1L << 32))
                    _wrap += 1L << 33;
                _lastPts = pts;
                _replay.BeginVideo((_wrap + pts) / 90000d, RandomAccess(packet));
            }
        }
        _replay.Write(packet);
    }

    public static int Pid(ReadOnlySpan<byte> packet) =>
        ((packet[1] & 0x1F) << 8) | packet[2];

    private static bool RandomAccess(ReadOnlySpan<byte> packet)
    {
        var afc = (packet[3] >> 4) & 0x3;
        if (afc != 2 && afc != 3)
            return false;
        if (packet[4] == 0)
            return false;
        return (packet[5] & 0x40) != 0;
    }

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> packet, bool psi)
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
        return packet[offset..];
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

}

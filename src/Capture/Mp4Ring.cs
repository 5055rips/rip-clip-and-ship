namespace RipClipShip.Capture;

// Fragmented MP4 ring. One fragment is one keyframe interval.
// The init boxes stay, and older fragments fall off the back.
public sealed class Mp4Ring : IClipBuffer
{
    private readonly object _gate = new();
    private readonly double _seconds;
    private readonly long _maxBytes;
    private readonly List<byte[]> _init = [];
    private readonly List<Fragment> _closed = [];
    private Fragment? _current;
    private byte[] _pending = new byte[1024 * 1024];
    private int _pendingLen;
    private bool _started;
    private int _videoTrackId;
    private int _timescale;

    public Mp4Ring(double seconds, long maxBytes)
    {
        _seconds = Math.Max(1, seconds);
        _maxBytes = Math.Max(64 * 1024, maxBytes);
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
            Ensure(data.Length);
            data.CopyTo(_pending.AsSpan(_pendingLen));
            _pendingLen += data.Length;
            Drain();
            Trim();
        }
    }

    public byte[] Snapshot()
    {
        lock (_gate)
        {
            var parts = new List<byte[]>();
            parts.AddRange(_init);
            foreach (var fragment in _closed)
                AddComplete(parts, fragment);
            if (_current != null)
                AddComplete(parts, _current);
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

    private void Drain()
    {
        var offset = 0;
        while (_pendingLen - offset >= 8)
        {
            var size = ReadU32(offset);
            var header = 8;
            if (size == 1)
            {
                if (_pendingLen - offset < 16)
                    break;
                var large = ReadU64(offset + 8);
                if (large > int.MaxValue)
                {
                    offset++;
                    continue;
                }

                size = (int)large;
                header = 16;
            }

            if (size < header)
            {
                offset++;
                continue;
            }

            if (_pendingLen - offset < size)
                break;
            var type = System.Text.Encoding.ASCII.GetString(_pending, offset + 4, 4);
            var box = new byte[size];
            Buffer.BlockCopy(_pending, offset, box, 0, size);
            Take(type, box);
            offset += size;
        }

        if (offset > 0)
        {
            Buffer.BlockCopy(_pending, offset, _pending, 0, _pendingLen - offset);
            _pendingLen -= offset;
        }
    }

    private void Take(string type, byte[] box)
    {
        if (type == "moov")
            ReadMovie(box);
        if (type == "moof")
        {
            if (_current != null)
                _closed.Add(_current);
            _current = new Fragment { Start = ReadFragmentStart(box) };
            _started = true;
        }

        if (!_started)
            _init.Add(box);
        else
            _current?.Boxes.Add(box);
    }

    private void Trim()
    {
        while (_closed.Count > 0 && (OverTime() || ByteCount() > _maxBytes))
            _closed.RemoveAt(0);
    }

    // Each frame is its own fragment. Count only when the file has no timestamps.
    private bool OverTime()
    {
        if (_timescale > 0 && TrySpan(out var span))
            return span > _seconds;
        return _closed.Count > _seconds;
    }

    private double SpanSeconds()
    {
        if (_timescale > 0 && TrySpan(out var span))
            return span;
        return _closed.Count + (_current == null ? 0 : 1);
    }

    private bool TrySpan(out double seconds)
    {
        long first = -1;
        long last = -1;
        foreach (var fragment in _closed)
            Note(fragment, ref first, ref last);
        if (_current != null)
            Note(_current, ref first, ref last);
        if (first < 0 || last < first)
        {
            seconds = 0;
            return false;
        }

        seconds = (last - first) / (double)_timescale;
        return true;
    }

    private static void Note(Fragment fragment, ref long first, ref long last)
    {
        if (fragment.Start < 0)
            return;
        if (first < 0)
            first = fragment.Start;
        last = fragment.Start;
    }

    // A moof that has not received its mdat is still inside the current frame.
    private static void AddComplete(List<byte[]> parts, Fragment fragment)
    {
        var boxes = fragment.Boxes;
        var count = boxes.Count;
        if (count > 0 && BoxType(boxes[count - 1]) == "moof")
            count--;
        for (var i = 0; i < count; i++)
            parts.Add(boxes[i]);
    }

    private void ReadMovie(byte[] box)
    {
        foreach (var child in Children(box, 0, box.Length))
        {
            if (BoxType(box, child) != "trak")
                continue;
            var trackId = 0;
            var timescale = 0;
            var video = false;
            foreach (var part in Children(box, child.Offset, child.Size))
            {
                var kind = BoxType(box, part);
                if (kind == "tkhd")
                    trackId = TrackId(box, part);
                else if (kind == "mdia")
                {
                    foreach (var media in Children(box, part.Offset, part.Size))
                    {
                        var mediaKind = BoxType(box, media);
                        if (mediaKind == "mdhd")
                            timescale = Timescale(box, media);
                        else if (mediaKind == "hdlr" && IsVideo(box, media))
                            video = true;
                    }
                }
            }

            if (video && timescale > 0)
            {
                _videoTrackId = trackId;
                _timescale = timescale;
                return;
            }
        }
    }

    private long ReadFragmentStart(byte[] box)
    {
        foreach (var child in Children(box, 0, box.Length))
        {
            if (BoxType(box, child) != "traf")
                continue;
            var track = 0;
            long time = -1;
            foreach (var part in Children(box, child.Offset, child.Size))
            {
                var kind = BoxType(box, part);
                if (kind == "tfhd")
                    track = TrackId(box, part);
                else if (kind == "tfdt")
                    time = DecodeTime(box, part);
            }

            if (time < 0)
                continue;
            if (_videoTrackId == 0 || track == _videoTrackId)
                return time;
        }

        return -1;
    }

    private readonly record struct Slice(int Offset, int Size);

    private static IEnumerable<Slice> Children(byte[] data, int offset, int size)
    {
        var end = offset + size;
        var at = offset + HeaderSize(data, offset, end);
        while (at + 8 <= end && TrySlice(data, at, end, out var child))
        {
            yield return child;
            at += child.Size;
        }
    }

    private static bool TrySlice(byte[] data, int offset, int limit, out Slice slice)
    {
        var header = HeaderSize(data, offset, limit);
        var size = ReadSize(data, offset, limit);
        if (header < 8 || size < header || offset + size > limit)
        {
            slice = default;
            return false;
        }

        slice = new Slice(offset, size);
        return true;
    }

    private static int HeaderSize(byte[] data, int offset, int limit)
    {
        if (offset + 8 > limit)
            return 0;
        return ReadU32At(data, offset) == 1 ? 16 : 8;
    }

    private static int ReadSize(byte[] data, int offset, int limit)
    {
        if (offset + 8 > limit)
            return 0;
        var size = ReadU32At(data, offset);
        if (size != 1)
            return size;
        if (offset + 16 > limit)
            return 0;
        var large = ReadU64At(data, offset + 8);
        return large > int.MaxValue ? 0 : (int)large;
    }

    private static int TrackId(byte[] data, Slice box)
    {
        var version = data[box.Offset + 8];
        var at = box.Offset + (version == 1 ? 28 : 20);
        // tfhd stores the track id immediately after the version and flags.
        if (BoxType(data, box) == "tfhd")
            at = box.Offset + 12;
        if (at + 4 > box.Offset + box.Size)
            return 0;
        return ReadU32At(data, at);
    }

    private static int Timescale(byte[] data, Slice box)
    {
        var version = data[box.Offset + 8];
        var at = box.Offset + (version == 1 ? 28 : 20);
        if (at + 4 > box.Offset + box.Size)
            return 0;
        return ReadU32At(data, at);
    }

    private static bool IsVideo(byte[] data, Slice box)
    {
        var at = box.Offset + 16;
        if (at + 4 > box.Offset + box.Size)
            return false;
        return BoxTypeAt(data, at) == "vide";
    }

    private static long DecodeTime(byte[] data, Slice box)
    {
        var version = data[box.Offset + 8];
        var at = box.Offset + 12;
        if (version == 1)
        {
            if (at + 8 > box.Offset + box.Size)
                return -1;
            return ReadU64At(data, at);
        }

        if (at + 4 > box.Offset + box.Size)
            return -1;
        return ReadU32At(data, at);
    }

    private static string BoxType(byte[] data, Slice box) => BoxTypeAt(data, box.Offset + 4);

    private static string BoxType(byte[] box) => box.Length >= 8 ? BoxTypeAt(box, 4) : "";

    private static string BoxTypeAt(byte[] data, int offset) =>
        System.Text.Encoding.ASCII.GetString(data, offset, 4);

    private static int ReadU32At(byte[] data, int offset) =>
        (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private static long ReadU64At(byte[] data, int offset)
    {
        long value = 0;
        for (var i = 0; i < 8; i++)
            value = (value << 8) | data[offset + i];
        return value;
    }

    private long ByteCount()
    {
        long bytes = _init.Sum(b => (long)b.Length);
        foreach (var fragment in _closed)
            bytes += fragment.Boxes.Sum(b => (long)b.Length);
        if (_current != null)
            bytes += _current.Boxes.Sum(b => (long)b.Length);
        return bytes;
    }

    private void Ensure(int incoming)
    {
        if (_pendingLen + incoming <= _pending.Length)
            return;
        var grown = new byte[Math.Max(_pending.Length * 2, _pendingLen + incoming)];
        Buffer.BlockCopy(_pending, 0, grown, 0, _pendingLen);
        _pending = grown;
    }

    private int ReadU32(int offset)
    {
        var value = ((uint)_pending[offset] << 24)
            | ((uint)_pending[offset + 1] << 16)
            | ((uint)_pending[offset + 2] << 8)
            | _pending[offset + 3];
        return value > int.MaxValue ? 0 : (int)value;
    }

    private long ReadU64(int offset)
    {
        long value = 0;
        for (var i = 0; i < 8; i++)
            value = (value << 8) | _pending[offset + i];
        return value;
    }

    private sealed class Fragment
    {
        public List<byte[]> Boxes { get; } = [];
        public long Start { get; set; } = -1;
    }
}

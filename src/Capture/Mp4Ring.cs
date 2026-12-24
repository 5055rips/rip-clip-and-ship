namespace RipClipShip.Capture;

// FFmpeg writes a separate moof/mdat for each video or audio sample.
// Commit only complete pairs and evict whole video keyframe groups.
public sealed class Mp4Ring : IClipBuffer
{
    private readonly object _gate = new();
    private readonly ReplayBuffer _replay;
    private readonly List<byte[]> _init = [];
    private int _untimedFrames;
    private byte[] _pending = new byte[1024 * 1024];
    private int _pendingLen;
    private bool _started;
    private int _videoTrackId;
    private int _timescale;

    public Mp4Ring(double seconds, long maxBytes)
    {
        _replay = new ReplayBuffer(Math.Max(1, seconds), Math.Max(64 * 1024, maxBytes));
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
            Ensure(data.Length);
            data.CopyTo(_pending.AsSpan(_pendingLen));
            _pendingLen += data.Length;
            Drain();
        }
    }

    public ClipSnapshot Snapshot(double throughSeconds = double.PositiveInfinity)
    {
        lock (_gate)
            return _replay.Snapshot(throughSeconds, _init);
    }

    private void Drain()
    {
        var offset = 0;
        while (TrySlice(_pending, offset, _pendingLen, out var box))
        {
            var type = _pending.AsSpan(offset + 4, 4);
            if (type.SequenceEqual("moof"u8))
            {
                _started = true;
                var next = offset + box.Size;
                if (!TrySlice(_pending, next, _pendingLen, out var media))
                    break;
                if (!_pending.AsSpan(next + 4, 4).SequenceEqual("mdat"u8))
                    throw new InvalidDataException("Expected media data after an MP4 fragment.");
                var video = TryReadVideo(box, out var time, out var keyframe);
                if (video)
                    _replay.BeginVideo(time, keyframe);
                _replay.Write(_pending.AsSpan(offset, box.Size + media.Size));
                if (video)
                    _replay.CompleteVideo();
                offset = next + media.Size;
                continue;
            }
            if (!_started)
            {
                var init = _pending.AsSpan(offset, box.Size).ToArray();
                if (type.SequenceEqual("moov"u8))
                    ReadMovie(init);
                _init.Add(init);
            }
            // A terminal mfra indexes the original file, not the retained slice.
            offset += box.Size;
        }

        if (offset > 0)
        {
            Buffer.BlockCopy(_pending, offset, _pending, 0, _pendingLen - offset);
            _pendingLen -= offset;
        }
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

    private bool TryReadVideo(Slice moof, out double seconds, out bool keyframe)
    {
        seconds = 0;
        keyframe = true;
        if (_timescale <= 0)
        {
            seconds = _untimedFrames++;
            return true;
        }

        var at = moof.Offset + HeaderSize(_pending, moof.Offset, _pendingLen);
        while (TrySlice(_pending, at, moof.Offset + moof.Size, out var child))
        {
            at += child.Size;
            if (!_pending.AsSpan(child.Offset + 4, 4).SequenceEqual("traf"u8))
                continue;
            var track = 0;
            long time = -1;
            var flags = 0;
            var partAt = child.Offset + HeaderSize(_pending, child.Offset, at);
            while (TrySlice(_pending, partAt, at, out var part))
            {
                var kind = _pending.AsSpan(partAt + 4, 4);
                var end = partAt + part.Size;
                if (part.Size >= 16 && kind.SequenceEqual("tfhd"u8))
                {
                    track = ReadU32At(_pending, partAt + 12);
                    if (track != _videoTrackId)
                        break;
                    var fields = ReadU32At(_pending, partAt + 8);
                    var pos = partAt + 16 + ((fields & 1) != 0 ? 8 : 0)
                        + ((fields & 2) != 0 ? 4 : 0) + ((fields & 8) != 0 ? 4 : 0)
                        + ((fields & 16) != 0 ? 4 : 0);
                    if ((fields & 32) != 0 && pos + 4 <= end)
                        flags = ReadU32At(_pending, pos);
                }
                else if (part.Size >= 16 && kind.SequenceEqual("tfdt"u8))
                    time = DecodeTime(_pending, part);
                else if (part.Size >= 16 && kind.SequenceEqual("trun"u8))
                {
                    // first_sample_flags or per-sample flags override tfhd's default.
                    var fields = ReadU32At(_pending, partAt + 8);
                    var pos = partAt + 16 + ((fields & 1) != 0 ? 4 : 0);
                    if ((fields & 4) == 0)
                        pos += ((fields & 0x100) != 0 ? 4 : 0) + ((fields & 0x200) != 0 ? 4 : 0);
                    if ((fields & 0x404) != 0 && pos + 4 <= end)
                        flags = ReadU32At(_pending, pos);
                }
                partAt = end;
            }

            if (time < 0 || track != _videoTrackId)
                continue;
            seconds = time / (double)_timescale;
            keyframe = (flags & 0x00010000) == 0 && (flags & 0x03000000) != 0x01000000;
            return true;
        }
        return false;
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

    private void Ensure(int incoming)
    {
        if (_pendingLen + incoming <= _pending.Length)
            return;
        var grown = new byte[Math.Max(_pending.Length * 2, _pendingLen + incoming)];
        Buffer.BlockCopy(_pending, 0, grown, 0, _pendingLen);
        _pending = grown;
    }

}

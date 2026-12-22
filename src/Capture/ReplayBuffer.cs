namespace RipClipShip.Capture;

public interface IClipBuffer
{
    double DurationSeconds { get; }
    double LatestSeconds { get; }
    void Append(ReadOnlySpan<byte> data);
    ClipSnapshot Snapshot(double throughSeconds = double.PositiveInfinity);
}

// The writer only appends beyond these slices. Eviction drops references; it
// never reuses a page while a save is still reading it.
public sealed class ClipSnapshot
{
    private readonly List<ReadOnlyMemory<byte>> _parts = [];
    internal int VideoFrames { get; set; }
    public long Length { get; private set; }
    public double DurationSeconds { get; internal set; }
    public double LatestSeconds { get; internal set; }

    internal void Add(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.IsEmpty)
            return;
        _parts.Add(bytes);
        Length += bytes.Length;
    }

    public void WriteTo(Stream output)
    {
        foreach (var part in _parts)
            output.Write(part.Span);
    }
}

// Called under the owning demuxer's lock. Index pictures, not individual
// transport packets. A keyframe starts a new independently decodable group.
internal sealed class ReplayBuffer(double seconds, long maxBytes)
{
    private const int PageSize = 64 * 1024;
    private readonly Queue<Group> _groups = new();
    private Group? _current;
    private long _bytes;
    private double _origin = -1;
    private double _frameTime;
    private int _frameStart;
    private bool _pending;

    public double LatestSeconds { get; private set; }
    public double DurationSeconds => _groups.TryPeek(out var first)
        ? Math.Max(0, LatestSeconds - first.Start) : 0;

    public void BeginVideo(double time, bool keyframe)
    {
        if (_origin < 0)
            _origin = time;
        _frameTime = Math.Max(0, time - _origin);
        if (keyframe)
        {
            _current = new Group(_frameTime);
            _groups.Enqueue(_current);
        }
        _frameStart = _current?.Length ?? 0;
        _pending = true;
    }

    public void CompleteVideo()
    {
        if (!_pending)
            return;
        _pending = false;
        LatestSeconds = Math.Max(LatestSeconds, _frameTime);
        _current?.Frames.Add((_frameTime, _frameStart));
        while (_groups.Count > 1 && DurationSeconds > seconds)
            _bytes -= _groups.Dequeue().Length;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        if (_current == null)
            return;
        _current.Write(bytes);
        _bytes += bytes.Length;
        while (_bytes > maxBytes && _groups.Count > 0)
            _bytes -= _groups.Dequeue().Length;
        // A broken encoder with no more keyframes must not grow unbounded.
        if (_groups.Count == 0)
            _current = null;
    }

    public ClipSnapshot Snapshot(double through, IReadOnlyList<byte[]>? init = null)
    {
        var result = new ClipSnapshot();
        if (!_groups.TryPeek(out var first) || first.Start > through || first.Frames.Count == 0)
            return result;
        if (init != null)
            foreach (var part in init)
                result.Add(part);

        foreach (var group in _groups)
        {
            if (group.Start > through || group.Frames.Count == 0)
                break;
            var length = _pending && group == _current ? _frameStart : group.Length;
            var last = group.Frames.Count - 1;
            while (last >= 0 && group.Frames[last].Time > through)
                length = group.Frames[last--].Offset;
            if (last < 0)
                break;
            result.LatestSeconds = group.Frames[last].Time;
            result.VideoFrames += last + 1;
            group.AddPrefix(result, length);
            if (last < group.Frames.Count - 1)
                break;
        }
        result.DurationSeconds = Math.Max(0, result.LatestSeconds - first.Start);
        return result;
    }

    private sealed class Group(double start)
    {
        private readonly List<byte[]> _pages = [];
        public double Start { get; } = start;
        public int Length { get; private set; }
        public List<(double Time, int Offset)> Frames { get; } = [];

        public void Write(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                var offset = Length % PageSize;
                if (offset == 0)
                    _pages.Add(GC.AllocateUninitializedArray<byte>(PageSize));
                var count = Math.Min(data.Length, PageSize - offset);
                data[..count].CopyTo(_pages[^1].AsSpan(offset));
                Length += count;
                data = data[count..];
            }
        }

        public void AddPrefix(ClipSnapshot result, int length)
        {
            foreach (var page in _pages)
            {
                if (length <= 0)
                    break;
                result.Add(page.AsMemory(0, Math.Min(length, PageSize)));
                length -= PageSize;
            }
        }
    }
}

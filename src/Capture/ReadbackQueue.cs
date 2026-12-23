namespace RipClipShip.Capture;

// Only the D3D pump owns these slots. Never reuse one until Unmap.
// If progress stalls, drain outstanding copies in FIFO order before switching back.
internal sealed class ReadbackQueue
{
    private readonly bool[] _keepBlank = new bool[2];
    private int _head, _count, _misses;
    internal bool Full => _count == 2;
    internal bool Fallback { get; private set; }
    internal int Pending => _count;
    internal int Head => _count == 0 ? throw new InvalidOperationException("No copy pending.") : _head;
    internal bool KeepBlank => _keepBlank[Head];
    internal int Next => Full || Fallback ? throw new InvalidOperationException("No free staging texture.") : (_head + _count) % 2;

    internal void Submitted(bool keepBlank)
    {
        _keepBlank[Next] = keepBlank;
        _count++;
    }

    internal void Drain() => Fallback = true;

    internal void Retire(bool stalled)
    {
        if (_count == 0) throw new InvalidOperationException("No copy pending.");
        _head ^= 1;
        _count--;
        _misses = stalled ? _misses + 1 : 0;
        if (_misses >= 3) Drain();
    }
}

// Counters belong to the capture session, never the clip window.
internal sealed class ReadbackMetrics
{
    private int _timeouts, _overlaps;
    internal volatile string Mode = "single";
    internal void Timeout() => Interlocked.Increment(ref _timeouts);
    internal void Overlap() => Interlocked.Increment(ref _overlaps);
    internal ReadbackTotals Snapshot() => new(Mode, Volatile.Read(ref _timeouts), Volatile.Read(ref _overlaps));
}

internal sealed record ReadbackTotals(string Mode, int Timeouts, int Overlaps);

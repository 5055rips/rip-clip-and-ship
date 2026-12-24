using System.Runtime.InteropServices;

namespace RipClipShip.Capture;

// A single producer trades frames with a single pipe writer. Never allocate
// the emergency capacity up front or reuse a frame before the writer lets go.
internal sealed class FrameBacklog
{
    private readonly Queue<(byte[]? Picture, long Pts)> _pending = new();
    private readonly Queue<byte[]> _returned = new();
    private readonly CancellationToken _stop;
    private readonly int _normal, _frameBytes, _fps;
    private readonly Func<long> _available;
    private int _limit, _quiet;
    internal int RetainedSpareCount { get { lock (_pending) return _returned.Count; } }
    private bool _finished;

    public FrameBacklog(int frameBytes, int fps, CancellationToken stop, Func<long>? available = null)
    {
        _frameBytes = frameBytes;
        _fps = fps;
        _stop = stop;
        _available = available ?? AvailableMemory;
        _limit = _normal = Capacity(frameBytes, fps);
    }

    internal static int Capacity(int frameBytes, int fps) =>
        Math.Clamp((128 << 20) / frameBytes - 2, 1, Math.Max(1, fps / 2));

    // Only consulted on saturation. Leave at least 2 GiB free and never
    // budget more than 1/16 of available RAM or commit for the raw queue.
    internal static int BurstCapacity(int frameBytes, int fps, long available)
    {
        var budget = Math.Min(1200L << 20, Math.Max(0, available - (2L << 30)) / 16);
        var frames = Math.Min((int)(budget / frameBytes) - 2, fps * 8 / 5);
        return Math.Max(Capacity(frameBytes, fps), frames);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Length, Load;
        internal ulong Physical, FreePhysical, Commit, FreeCommit, Virtual, FreeVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    internal static long AvailableMemory()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? (long)Math.Min(memory.FreePhysical, memory.FreeCommit) : 0;
    }

    // Wait until the next fresh picture needs a slot. By then the writer
    // usually returned its previous frame. Never wait for a busy writer.
    internal byte[] RentSlot()
    {
        lock (_pending)
        {
            if (_returned.TryDequeue(out var spare)) return spare;
        }
        return GC.AllocateUninitializedArray<byte>(_frameBytes);
    }

    // Ownership moves to the writer. Null repeats its last picture.
    internal int Post(byte[]? picture, long pts)
    {
        int depth;
        lock (_pending)
        {
            _stop.ThrowIfCancellationRequested();
            if (_pending.Count >= _limit && _limit == _normal)
                _limit = BurstCapacity(_frameBytes, _fps, _available());
            while (_pending.Count >= _limit && !_finished)
            {
                // Periodic cancellation check also covers a writer that failed to start.
                Monitor.Wait(_pending, 50);
                _stop.ThrowIfCancellationRequested();
            }
            if (_finished) throw new InvalidOperationException("Frame queue closed.");
            _pending.Enqueue((picture, pts));
            depth = _pending.Count;
            if (depth > 2) _quiet = 0;
            else if (_quiet < _fps * 3 && ++_quiet == _fps * 3)
            {
                _limit = _normal;
                // Release burst-sized buffers after recovery. No forced collection
                // on the capture thread, and no changes to encoded replay pages.
                while (_returned.Count > 2) _returned.Dequeue();
            }
            if (depth == 1) Monitor.Pulse(_pending);
        }
        return depth;
    }

    internal void Finish()
    {
        lock (_pending)
        {
            _finished = true;
            Monitor.PulseAll(_pending);
        }
    }

    internal void Drain(Action<byte[], long> write)
    {
        using var wake = _stop.Register(Finish);
        byte[]? last = null;
        while (true)
        {
            long pts;
            lock (_pending)
            {
                while (_pending.Count == 0 && !_finished) Monitor.Wait(_pending);
                _stop.ThrowIfCancellationRequested();
                if (_pending.Count == 0) return;
                var frame = _pending.Dequeue();
                pts = frame.Pts;
                if (frame.Picture != null)
                {
                    if (last != null) _returned.Enqueue(last);
                    last = frame.Picture;
                }
                while (_returned.Count > _limit) _returned.Dequeue();
                if (_pending.Count == _limit - 1) Monitor.Pulse(_pending);
            }
            write(last ?? throw new InvalidOperationException("Missing initial frame."), pts);
        }
    }
}

using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace RipClipShip.Capture;

// Single producer and consumer. Only pending pictures can be evicted.
// Ownership of a picture passes to its first surviving repeat.
internal sealed class PendingFrames<T>(int capacity, Func<T, bool> present, Action<T> release)
{
    private readonly (T Picture, long Pts)[] _items = new (T, long)[capacity];
    private int _head, _count;
    private bool _finished;
    internal int Depth { get { lock (_items) return _count; } }
    internal bool Dropped { get; private set; }

    internal int Post(T picture, long pts, CancellationToken token)
    {
        lock (_items)
        {
            token.ThrowIfCancellationRequested();
            if (_finished) throw new InvalidOperationException("Frame queue closed.");
            Dropped = _count == capacity;
            if (Dropped)
            {
                var old = Take().Picture;
                if (present(old))
                {
                    if (_count > 0 && !present(_items[_head].Picture))
                        _items[_head].Picture = old;
                    else if (_count == 0 && !present(picture))
                        picture = old;
                    else release(old);
                }
            }
            _items[(_head + _count) % capacity] = (picture, pts);
            if (++_count == 1) Monitor.Pulse(_items);
            return _count;
        }
    }

    private (T Picture, long Pts) Take()
    {
        var item = _items[_head];
        _items[_head] = default;
        _head = (_head + 1) % capacity;
        _count--;
        return item;
    }

    internal void Finish()
    {
        lock (_items)
        {
            _finished = true;
            Monitor.PulseAll(_items);
        }
    }

    internal void Drain(Action<T, long> write, CancellationToken stop)
    {
        using var wake = stop.Register(Finish);
        T last = default!;
        try
        {
            while (true)
            {
                (T Picture, long Pts) item;
                lock (_items)
                {
                    while (_count == 0 && !_finished) Monitor.Wait(_items);
                    stop.ThrowIfCancellationRequested();
                    if (_count == 0) return;
                    item = Take();
                }
                if (present(item.Picture))
                {
                    if (present(last)) release(last);
                    last = item.Picture;
                }
                if (!present(last)) throw new InvalidOperationException("Missing initial frame.");
                write(last, item.Pts);
            }
        }
        finally { if (present(last)) release(last); }
    }

    // Called after both threads have stopped.
    internal void Clear()
    {
        while (_count > 0)
        {
            var picture = Take().Picture;
            if (present(picture)) release(picture);
        }
    }
}

internal sealed class FrameBacklog
{
    private readonly ConcurrentQueue<byte[]> _returned = new();
    private readonly PendingFrames<byte[]?> _pending;
    private readonly CancellationToken _stop;
    private readonly int _frameBytes;

    public FrameBacklog(int frameBytes, int fps, CancellationToken stop)
    {
        _frameBytes = frameBytes;
        _stop = stop;
        _pending = new(Capacity(frameBytes, fps), p => p != null, p => _returned.Enqueue(p!));
    }

    internal bool Dropped => _pending.Dropped;
    internal byte[] RentSlot() => _returned.TryDequeue(out var spare)
        ? spare : GC.AllocateUninitializedArray<byte>(_frameBytes);
    internal int Post(byte[]? picture, long pts) => _pending.Post(picture, pts, _stop);
    internal void Finish() => _pending.Finish();
    internal void Drain(Action<byte[], long> write) => _pending.Drain((p, t) => write(p!, t), _stop);

    internal static int Capacity(int frameBytes, int fps) =>
        Math.Clamp((128 << 20) / frameBytes - 2, 1, Math.Max(1, fps / 2));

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
}

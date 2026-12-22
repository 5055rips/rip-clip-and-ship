using System.Collections.Concurrent;

namespace RipClipShip.Capture;

// Single producer and single pipe writer. Only queue a buffer for a new image.
// A repeat references the last image on the writer side, never a mutable capture slot.
internal sealed class FrameBacklog
{
    private readonly BlockingCollection<(byte[]? Picture, long Pts)> _pending;
    private readonly ConcurrentQueue<byte[]> _returned = new();
    private readonly CancellationToken _stop;

    public FrameBacklog(int frameBytes, int fps, CancellationToken stop)
    {
        _stop = stop;
        _pending = new(Capacity(frameBytes, fps));
    }

    // Allocate on demand. Allow for the writer's current image and a handoff
    // in addition to the queued images. Never reserve half a second of raw 4K up front.
    internal static int Capacity(int frameBytes, int fps) =>
        Math.Clamp((128 << 20) / frameBytes - 2, 1, Math.Max(1, fps / 2));

    internal void Post(ref byte[] picture, bool fresh, long pts)
    {
        _pending.Add((fresh ? picture : null, pts), _stop);
        if (fresh)
            picture = _returned.TryDequeue(out var spare) ? spare : GC.AllocateUninitializedArray<byte>(picture.Length);
    }

    internal void Finish() => _pending.CompleteAdding();

    internal void Drain(Action<byte[], long> write)
    {
        byte[]? last = null;
        foreach (var frame in _pending.GetConsumingEnumerable(_stop))
        {
            if (frame.Picture != null)
            {
                if (last != null) _returned.Enqueue(last);
                last = frame.Picture;
            }
            write(last ?? throw new InvalidOperationException("Missing initial frame."), frame.Pts);
        }
    }
}

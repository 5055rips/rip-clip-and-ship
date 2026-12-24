using System.Collections.Concurrent;

namespace RipClipShip.Capture;

// The producer owns a frame until Add succeeds. The consumer owns the last
// picture across repeat ticks. Neither a full queue nor cancellation drops a
// frame into a pool that the encoder might still be reading.
internal sealed class DirectQueue(int capacity, Action<nint> release) : IDisposable
{
    private readonly BlockingCollection<(nint Frame, long Pts)> _queue = new(capacity);
    internal int Depth => _queue.Count;
    internal void Post(nint frame, long pts, CancellationToken token)
    {
        try { _queue.Add((frame, pts), token); }
        catch { if (frame != 0) release(frame); throw; }
    }
    internal void Complete() => _queue.CompleteAdding();
    internal void Drain(Action<nint, long> send, CancellationToken token)
    {
        nint last = 0;
        try
        {
            foreach (var item in _queue.GetConsumingEnumerable(token))
            {
                if (item.Frame != 0)
                {
                    if (last != 0) release(last);
                    last = item.Frame;
                }
                if (last == 0) throw new InvalidOperationException("Missing initial GPU frame.");
                send(last, item.Pts);
            }
        }
        finally { if (last != 0) release(last); }
    }
    public void Dispose()
    {
        while (_queue.TryTake(out var item))
            if (item.Frame != 0) release(item.Frame);
        _queue.Dispose();
    }
}

public sealed partial class FrameFeed
{
    internal bool Direct { get; }
    internal Task Completion => _task;
    private volatile string? _directError;
    internal string? DirectError => _directError;

    private void DirectLoop(DirectEncoder encoder, int capacity)
    {
        using (encoder)
        using (var queue = new DirectQueue(capacity, DirectEncoder.Release))
        {
            var token = _cancel.Token;
            Task? writer = null;
            timeBeginPeriod(1);
            try
            {
                _pipe.WaitForConnectionAsync(token).GetAwaiter().GetResult();
                _mux.WriteHeader(_pipe);
                writer = Task.Factory.StartNew(() =>
                {
                    try { queue.Drain((frame, pts) => encoder.Send(frame, pts, _mux, _pipe), token); }
                    catch (Exception error) { FailDirect(error); }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                SampleLoop(encoder, queue, token);
            }
            catch (Exception error) { FailDirect(error); }
            finally
            {
                timeEndPeriod(1);
                queue.Complete();
                writer?.GetAwaiter().GetResult();
            }
        }
    }

    private void FailDirect(Exception error)
    {
        if (_cancel.IsCancellationRequested) return;
        _directError = error.Message;
        _cancel.Cancel();
        _pipe.Dispose();
    }

    private void SampleLoop(DirectEncoder encoder, DirectQueue queue, CancellationToken token)
    {
        using var timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2, 0x00100002);
        // Match the PCM cushion. Direct sampling needs no extra readback tick.
        var delay = new nint[Math.Clamp(_fps * WindowCapture.JitterMilliseconds / 1000, 3, 30)];
        long interval = Stopwatch.Frequency / _fps;
        long next = Stopwatch.GetTimestamp(), begin = next, last = -1;
        int slot = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                long now = Stopwatch.GetTimestamp();
                var sample = _capture.SampleGpu(encoder);
                var ready = delay[slot];
                delay[slot] = sample;
                slot = (slot + 1) % delay.Length;
                if (ready != 0 || last >= 0)
                {
                    if (last < 0)
                    {
                        Volatile.Write(ref _start, now);
                        Volatile.Write(ref _clockStarted, 1);
                    }
                    last = Math.Max(last + 1, (now - _start) * 1_000_000 / Stopwatch.Frequency);
                    var enqueueAt = Stopwatch.GetTimestamp();
                    queue.Post(ready, last, token);
                    Health?.Record(last, ready != 0, (int)Stopwatch.GetElapsedTime(enqueueAt).TotalMilliseconds, queue.Depth);
                }
                else if (Stopwatch.GetElapsedTime(begin).TotalSeconds > 3)
                    throw new TimeoutException("No GPU window frames during startup.");
                next += interval;
                var current = Stopwatch.GetTimestamp();
                if (next > current) WaitUntil(timer, next);
                else next = current;
            }
        }
        finally
        {
            foreach (var frame in delay)
                if (frame != 0) DirectEncoder.Release(frame);
        }
    }
}

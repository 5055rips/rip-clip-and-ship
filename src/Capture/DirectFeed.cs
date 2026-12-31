namespace RipClipShip.Capture;

internal sealed class DirectQueue(int capacity, Action<nint> release) : IDisposable
{
    private readonly PendingFrames<nint> _queue = new(capacity, p => p != 0, release);
    internal int Depth => _queue.Depth;
    internal bool Dropped => _queue.Dropped;
    internal int Post(nint frame, long pts, CancellationToken token)
    {
        try { return _queue.Post(frame, pts, token); }
        catch { if (frame != 0) release(frame); throw; }
    }
    internal void Complete() => _queue.Finish();
    internal void Drain(Action<nint, long> send, CancellationToken token) => _queue.Drain(send, token);
    public void Dispose() => _queue.Clear();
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
                    try
                    {
                        queue.Drain((frame, pts) =>
                        {
                            Health?.Pipeline.Age.Add(Math.Max(0, ElapsedSeconds * 1000 - pts / 1000d), 1000d / _fps);
                            encoder.Send(frame, pts, _mux, _pipe, Health?.Pipeline, 1000d / _fps);
                        }, token);
                    }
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
                Health?.Pipeline.Sample.Add(Stopwatch.GetElapsedTime(now).TotalMilliseconds, 1000d / _fps);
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
                    var depth = queue.Post(ready, last, token);
                    Health?.Record(last, ready != 0, (int)Stopwatch.GetElapsedTime(enqueueAt).TotalMilliseconds, depth, queue.Dropped);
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

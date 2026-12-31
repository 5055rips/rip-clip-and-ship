using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RipClipShip.Capture;

// Writes one NV12 frame per tick from the latest game picture. The capture thread
// never waits on this pipe, so a slow encoder cannot freeze the window grab.
public sealed partial class FrameFeed : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly WindowCapture _capture;
    private readonly NutMux _mux;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Task _task;
    private readonly int _fps;
    private readonly byte[][] _slots;
    private long _start;
    private int _clockStarted;

    internal FrameHealth? Health { get; init; }
    public string ClientPath { get; }

    public double ElapsedSeconds
    {
        get
        {
            if (Volatile.Read(ref _clockStarted) == 0)
                return 0;
            var start = Volatile.Read(ref _start);
            return (Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency;
        }
    }

    public FrameFeed(WindowCapture capture, int fps) : this(capture, fps, null, 0) { }

    internal FrameFeed(WindowCapture capture, int fps, DirectEncoder? encoder, int capacity)
    {
        _capture = capture;
        _fps = Math.Clamp(fps, 1, 240);
        Direct = encoder != null;
        _mux = new NutMux(capture.Width, capture.Height, _fps, encoder is { Av1: false }, encoder is { Av1: true } ? encoder.Header : null);
        var delay = Math.Clamp(_fps * WindowCapture.JitterMilliseconds / 1000, 3, 30);
        // The first tick of the delay belongs to the asynchronous GPU readback.
        _slots = new byte[Direct ? 0 : delay - 1][];
        for (var i = 0; i < _slots.Length; i++)
            _slots[i] = new byte[capture.FrameBytes];
        var name = "RipClipShip" + Guid.NewGuid().ToString("N");
        ClientPath = @"\\.\pipe\" + name;
        // One frame in the pipe makes every encoder pause stop the clock, and the
        // clip then freezes. Hold about a fifth of a second so a short pause can pass.
        var bufferedFrames = Math.Max(8, _fps / 5);
        var pipeBytes = (int)Math.Clamp((long)capture.FrameBytes * bufferedFrames, 1 << 20, 128 << 20);
        if (Direct) pipeBytes = 2 << 20;
        _pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, pipeBytes);
        _task = encoder == null ? Task.Run(Loop) : Task.Factory.StartNew(
            () => DirectLoop(encoder, capacity), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void Dispose()
    {
        _cancel.Cancel();
        try
        {
            _pipe.Dispose();
        }
        catch
        {
            // The reader may already be gone.
        }
    }

    private void Loop()
    {
        try
        {
            _pipe.WaitForConnectionAsync(_cancel.Token).Wait(_cancel.Token);
        }
        catch
        {
            return;
        }

        // The default Windows timer wakes in ~15ms steps. At 60 and 120 fps that
        // makes frames late. The picture still carries the clock time, so a late
        // frame holds instead of shortening the clip.
        var backlog = new FrameBacklog(_capture.FrameBytes, _fps, _cancel.Token);
        timeBeginPeriod(1);
        try
        {
            // High-resolution, one-shot wait: sleep to the deadline instead of
            // burning the last 1-3 ms of every frame in a spin loop.
            using var timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2, 0x00100002);
            byte[]? picture = new byte[_capture.FrameBytes];
            WindowCapture.FillStudioBlack(picture, _capture.Width, _capture.Height);
            var changed = new bool[_slots.Length];
            _mux.WriteHeader(_pipe);
            bool fromCapture = false;
            var writer = new Thread(() =>
            {
                try
                {
                    backlog.Drain((bytes, time) =>
                    {
                        Health?.Pipeline.Age.Add(Math.Max(0, ElapsedSeconds * 1000 - time / 1000d), 1000d / _fps);
                        var startWrite = Stopwatch.GetTimestamp();
                        _mux.WriteFrame(_pipe, bytes, time);
                        Health?.Pipeline.Pipe.Add(Stopwatch.GetElapsedTime(startWrite).TotalMilliseconds, 1000d / _fps);
                    });
                }
                catch (Exception) { _cancel.Cancel(); } // Broken pipe or shutdown wakes a blocked producer.
            }) { IsBackground = true, Name = "RipClipShip encoder input" };
            writer.Start();
            var ticksPerFrame = Math.Max(1, Stopwatch.Frequency / _fps);
            var next = Stopwatch.GetTimestamp();
            var slot = 0;
            var filling = _slots.Length + 1;
            var seen = false;
            var lastPts = -1L;
            while (!_cancel.IsCancellationRequested)
            {
                if (changed[slot])
                {
                    (picture, _slots[slot]) = (_slots[slot], picture ?? backlog.RentSlot());
                    fromCapture = true;
                }
                var sampleAt = Stopwatch.GetTimestamp();
                changed[slot] = _capture.TryTakeFrame(ref _slots[slot], out var requested);
                Health?.Pipeline.Sample.Add(Stopwatch.GetElapsedTime(sampleAt).TotalMilliseconds, 1000d / _fps);
                seen |= changed[slot] || requested;
                slot = (slot + 1) % _slots.Length;

                // The first frames only fill the same short cushion the audio uses.
                // Writing them now would start the picture late and leave the sound ahead.
                if (filling > 0)
                {
                    filling--;
                    if (seen)
                    {
                        next = Math.Max(next + ticksPerFrame, Stopwatch.GetTimestamp());
                        WaitUntil(timer, next);
                        continue;
                    }
                }

                var now = Stopwatch.GetTimestamp();
                if (Volatile.Read(ref _clockStarted) == 0)
                {
                    Volatile.Write(ref _start, now);
                    Volatile.Write(ref _clockStarted, 1);
                }

                // Timestamp before queueing. Draining a backlog must not speed up the replay.
                var start = Volatile.Read(ref _start);
                var pts = Math.Max(lastPts + 1, (now - start) * 1_000_000 / Stopwatch.Frequency);
                var depth = backlog.Post(picture, pts);
                picture = null;
                Health?.Record(pts, fromCapture, (int)Stopwatch.GetElapsedTime(now).TotalMilliseconds, depth, backlog.Dropped);
                fromCapture = false;
                lastPts = pts;

                next += ticksPerFrame;
                now = Stopwatch.GetTimestamp();
                if (next > now)
                    WaitUntil(timer, next);
                else
                    next = now;
            }
        }
        catch
        {
            // The encoder closed the pipe.
        }
        finally
        {
            backlog.Finish();
            timeEndPeriod(1);
        }
    }

    private static void WaitUntil(SafeWaitHandle timer, long deadline)
    {
        while (true)
        {
            var left = deadline - Stopwatch.GetTimestamp();
            if (left <= 0)
                return;
            // Negative due times are relative, in 100 ns units.
            var due = -Math.Max(1, left * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
            if (!timer.IsInvalid && SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)
                && WaitForSingleObject(timer, 1100) == 0)
                return;
            Thread.Sleep(Math.Max(1, (int)(left * 1000 / Stopwatch.Frequency)));
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr callback, IntPtr state, bool resume);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint period);
}

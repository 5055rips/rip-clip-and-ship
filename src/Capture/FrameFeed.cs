using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace RipClipShip.Capture;

// Writes one NV12 frame per tick from the latest game picture. The capture thread
// never waits on this pipe, so a slow encoder cannot freeze the window grab.
public sealed class FrameFeed : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly WindowCapture _capture;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Task _task;
    private readonly int _fps;
    private readonly byte[] _frame;
    private readonly byte[][] _slots;
    private readonly byte[] _black;

    public string ClientPath { get; }

    public FrameFeed(WindowCapture capture, int fps)
    {
        _capture = capture;
        _fps = Math.Clamp(fps, 1, 240);
        _frame = new byte[capture.FrameBytes];
        _black = new byte[capture.FrameBytes];
        WindowCapture.FillStudioBlack(_black, capture.Width, capture.Height);
        Buffer.BlockCopy(_black, 0, _frame, 0, _frame.Length);
        var delay = Math.Clamp(_fps * WindowCapture.JitterMilliseconds / 1000, 3, 30);
        _slots = new byte[delay + 2][];
        for (var i = 0; i < _slots.Length; i++)
            _slots[i] = new byte[capture.FrameBytes];
        var name = "RipClipShip" + Guid.NewGuid().ToString("N");
        ClientPath = @"\\.\pipe\" + name;
        var pipeBytes = Math.Max(1 << 20, capture.FrameBytes);
        _pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, pipeBytes);
        _task = Task.Run(Loop);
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
        // makes frames late, and a late frame used to disappear from the clip.
        timeBeginPeriod(1);
        try
        {
            var ticksPerFrame = Math.Max(1, Stopwatch.Frequency / _fps);
            var next = Stopwatch.GetTimestamp();
            var write = 0;
            var read = 0;
            var count = 0;
            var seen = false;
            var delay = _slots.Length - 2;
            var started = false;
            var start = 0L;
            var written = 0L;
            while (!_cancel.IsCancellationRequested)
            {
                if (_capture.CopyInto(_frame))
                    seen = true;
                else if (!seen)
                    Buffer.BlockCopy(_black, 0, _frame, 0, _frame.Length);
                Buffer.BlockCopy(_frame, 0, _slots[write], 0, _frame.Length);
                write = (write + 1) % _slots.Length;
                if (count < _slots.Length)
                    count++;
                var ready = count > delay;
                var picture = ready ? _slots[read] : _black;
                if (ready)
                {
                    read = (read + 1) % _slots.Length;
                    count--;
                }

                // The first frames only fill the same short cushion the audio uses.
                // Writing them now would start the picture late and leave the sound ahead.
                if (!ready && seen)
                {
                    next += ticksPerFrame;
                    var filling = Stopwatch.GetTimestamp();
                    if (next > filling)
                        WaitUntil(next);
                    else
                        next = filling;
                    continue;
                }

                if (!started)
                {
                    start = Stopwatch.GetTimestamp();
                    started = true;
                }

                // FFmpeg stamps each raw frame as one slot. A slot that is not written
                // shortens the clip, and playback runs fast. If a write waited on the
                // encoder, write the missed slots now so the frame count still matches
                // the time that passed. The picture held for those slots is the latest
                // delayed frame. Same at 30, 60, and 120.
                try
                {
                    while (!_cancel.IsCancellationRequested)
                    {
                        var due = 1 + (Stopwatch.GetTimestamp() - start) * _fps / Stopwatch.Frequency;
                        if (written >= due)
                            break;
                        _pipe.Write(picture, 0, picture.Length);
                        written++;
                    }
                }
                catch
                {
                    return;
                }

                var deadline = start + written * ticksPerFrame;
                var now = Stopwatch.GetTimestamp();
                if (deadline > now)
                    WaitUntil(deadline);
            }
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    private static void WaitUntil(long deadline)
    {
        while (true)
        {
            var left = deadline - Stopwatch.GetTimestamp();
            if (left <= 0)
                return;
            var milliseconds = left * 1000 / Stopwatch.Frequency;
            if (milliseconds > 2)
                Thread.Sleep((int)Math.Min(1000, milliseconds - 1));
            else
                Thread.SpinWait(80);
        }
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint period);
}

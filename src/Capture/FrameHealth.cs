using static System.FormattableString;

namespace RipClipShip.Capture;

// Bounded, session-local timing only. No pixels or per-frame heap allocations.
internal sealed class FrameHealth(int fps, int seconds, int width, int height, EncoderKind encoder, bool av1)
{
    internal ReadbackMetrics? Transfers { get; init; }
    private readonly record struct Tick(long Us, bool Fresh, int QueueWaitMs, int Depth);
    private readonly Tick[] _ticks = new Tick[(Math.Clamp(seconds, 30, 300) + 20) * Math.Clamp(fps, 1, 240)];
    private int _next, _count;

    internal void Record(long us, bool fresh, int queueWaitMs, int depth = 0)
    {
        lock (_ticks)
        {
            _ticks[_next] = new(us, fresh, queueWaitMs, depth);
            _next = (_next + 1) % _ticks.Length;
            if (_count < _ticks.Length) _count++;
        }
    }

    internal CaptureStats Read(double end, double duration, double lag)
    {
        var start = Math.Max(0, end - duration);
        var first = (long)Math.Round(start * 1e6);
        var last = (long)Math.Round(end * 1e6);
        var newer = last;
        long longest = 0;
        int total = 0, fresh = 0, stalls = 0, wait = 0, peak = 0;
        void Gap(long us)
        {
            longest = Math.Max(longest, newer - us);
            if (newer - us >= 250_000) stalls++;
            newer = us;
        }
        lock (_ticks)
        {
            for (int n = 1; n <= _count; n++)
            {
                var tick = _ticks[(_next + _ticks.Length - n) % _ticks.Length];
                if (tick.Us > last) continue;
                if (tick.Us < first) break;
                total++;
                wait = Math.Max(wait, tick.QueueWaitMs);
                peak = Math.Max(peak, tick.Depth);
                if (!tick.Fresh) continue;
                fresh++;
                Gap(tick.Us);
            }
        }
        Gap(first);
        return new(width, height, fps, encoder, av1, end - start, total, fresh, stalls,
            (int)(longest / 1000), wait, (int)(Math.Max(0, lag) * 1000)) { Transfers = Transfers?.Snapshot(), PeakDepth = peak };
    }
}

internal sealed record CaptureStats(int Width, int Height, int Fps, EncoderKind Encoder, bool Av1,
    double Seconds, int Frames, int Fresh, int Gaps, int MaxGapMs, int MaxQueueMs, int LagMs)
{
    public int PeakDepth { get; init; }
    public ReadbackTotals? Transfers { get; init; }

    public override string ToString()
    {
        var rate = Seconds >= 1 ? Invariant($"{Math.Max(0, Fresh - 1) / Seconds:0.0}") : "sampling";
        return Invariant($"Window Capture | {Width}x{Height} | {(Av1 ? "AV1" : "H.264")} | {Encoder} | target {Fps} fps") +
            Environment.NewLine + Invariant($"Fresh frames: ~{rate} fps over {Seconds:0.0}s | repeated: {Frames - Fresh}/{Frames}") +
            Environment.NewLine + Invariant($"Gaps >=250 ms: {Gaps} | longest: {MaxGapMs} ms") +
            Environment.NewLine + Invariant($"Max queue wait: {MaxQueueMs} ms | encoder output lag: {LagMs} ms") +
            (PeakDepth > 0 ? $" | peak queue: {PeakDepth} frames" : "") +
            (Transfers is { } t ? Environment.NewLine +
                $"Session GPU readback: {t.Mode} | wait timeouts: {t.Timeouts} | overlapping copies: {t.Overlaps}" : "");
    }
}

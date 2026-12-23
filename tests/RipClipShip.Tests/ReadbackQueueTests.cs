using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class ReadbackQueueTests
{
    [Fact]
    public void BothSlotsStayOwnedUntilRetiredInOrder()
    {
        var q = new ReadbackQueue();
        q.Submitted(false);
        q.Submitted(true);
        Assert.Throws<InvalidOperationException>(() => q.Submitted(false));
        Assert.Equal(0, q.Head);
        Assert.False(q.KeepBlank);
        q.Retire(false);
        Assert.Equal(1, q.Head);
        Assert.Equal(0, q.Next);
        q.Submitted(false);
        Assert.True(q.KeepBlank);
        q.Retire(false);
        Assert.False(q.KeepBlank);
        q.Retire(false);
        Assert.Throws<InvalidOperationException>(() => q.Retire(false));
    }

    [Fact]
    public void OnlyConsecutiveStallsRequireFallback()
    {
        var q = new ReadbackQueue();
        foreach (var slow in new[] {true, true, false, true, true})
        {
            q.Submitted(false);
            q.Retire(slow);
            Assert.False(q.Fallback);
        }
        q.Submitted(true);
        q.Submitted(false);
        q.Retire(true);
        Assert.True(q.Fallback);
        Assert.Throws<InvalidOperationException>(() => q.Submitted(false));
        Assert.False(q.KeepBlank);
        q.Retire(false);
        Assert.True(q.Fallback);
        Assert.Equal(0, q.Pending);
    }

    [Fact]
    public void UnsupportedMapDrainsBothSlotsBeforeFallback()
    {
        var q = new ReadbackQueue();
        q.Submitted(true);
        q.Submitted(false);
        q.Drain();
        Assert.True(q.KeepBlank);
        q.Retire(false);
        Assert.False(q.KeepBlank);
        q.Retire(false);
        Assert.True(q.Fallback);
        Assert.Equal(0, q.Pending);
    }

    [Fact]
    public void RollingMetricsKeepOlderSnapshotsStable()
    {
        var metrics = new ReadbackMetrics { Mode = "dual" };
        var health = new FrameHealth(60, 30, 3840, 2160, EncoderKind.Nvenc, false) { Transfers = metrics };
        metrics.Overlap();
        var before = health.Read(5, 5, 0);
        metrics.Timeout();
        metrics.Mode = "single (fallback)";
        Assert.Equal(new ReadbackTotals("dual", 0, 1), before.Transfers);
        Assert.Equal(new ReadbackTotals("single (fallback)", 1, 1), health.Read(6, 6, 0).Transfers);
    }
}

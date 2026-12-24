using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class MemoryReportTests
{
    [Fact]
    public void ReadingStatsDoesNotPinPagesOrChangeReplay()
    {
        var replay = new ReplayBuffer(1, 8 << 20);
        replay.BeginVideo(0, true);
        replay.Write(new byte[65537]);
        replay.CompleteVideo();
        var first = replay.Memory;
        Assert.Equal(65537L, first.Payload);
        Assert.Equal(131072L, first.Pages);
        Assert.Equal(0L, first.Spare);
        Assert.Equal(first, replay.Memory);
        replay.BeginVideo(2, true);
        replay.Write([1]);
        replay.CompleteVideo();
        Assert.Equal(1L, replay.Memory.Payload);
        Assert.Equal(131072L, replay.Memory.Spare);
    }

    [Fact]
    public void ReportsMemoryWithNoEncoderAndDoesNotExposePaths()
    {
        var text = MemoryReport.App();
        Assert.Contains("working set", text);
        Assert.Contains("private commit", text);
        Assert.Contains("process peak", text);
        Assert.DoesNotContain(Environment.ProcessPath!, text);
        Assert.Contains("unavailable", MemoryReport.Obs(null));
        var report = MemoryReport.Recorder(null, new ReplayMemory(59.9,60,90L<<20,91L<<20,0),3);
        Assert.Contains("59.9/60 s", report);
        Assert.Contains("90.0 MiB", report);
        Assert.Contains("audio tracks: 3", report);
    }

    [Fact]
    public void BothContainersReportEmptyBuffersBeforeRecording()
    {
        foreach (var stats in new[] { new TsRing(60, 1<<20).Memory, new Mp4Ring(60, 1<<20).Memory })
        {
            Assert.Equal(0, stats.Payload);
            Assert.Equal(60, stats.LimitSeconds);
        }
    }
}

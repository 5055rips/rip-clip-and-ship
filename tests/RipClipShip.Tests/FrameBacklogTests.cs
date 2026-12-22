using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class FrameBacklogTests
{
    [Fact]
    public async Task BlockedWriterKeepsNewFramesAndOriginalTimestamps()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var queue = new FrameBacklog(4, 60, stop.Token);
        var frames = new List<(byte Value, long Time)>();
        var writer = Task.Run(() => queue.Drain((bytes, pts) =>
        {
            entered.Set();
            resume.Wait(stop.Token);
            frames.Add((bytes[0], pts));
        }));
        byte[] picture = [1, 0, 0, 0];
        queue.Post(ref picture, true, 0);
        entered.Wait(stop.Token);
        picture[0] = 2;
        queue.Post(ref picture, true, 16_668);
        queue.Post(ref picture, false, 33_333);
        picture[0] = 3;
        queue.Post(ref picture, true, 51_000);
        picture[0] = 4;
        queue.Finish();
        resume.Set();
        await writer;
        Assert.Equal(new (byte, long)[] { (1, 0), (2, 16_668), (2, 33_333), (3, 51_000) }, frames);
    }

    [Fact]
    public void SaturatedQueueCanBeCancelled()
    {
        using var stop = new CancellationTokenSource();
        var queue = new FrameBacklog(8, 2, stop.Token);
        var frame = new byte[8];
        queue.Post(ref frame, true, 0);
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => queue.Post(ref frame, true, 1));
    }

    [Theory]
    [InlineData(3840, 2160, 60)]
    [InlineData(3440, 1440, 120)]
    [InlineData(1920, 1080, 30)]
    public void RawFrameQueueIsBounded(int width, int height, int fps)
    {
        int bytes = width * height * 3 / 2;
        int frames = FrameBacklog.Capacity(bytes, fps);
        Assert.InRange(frames, 1, fps / 2);
        Assert.True((frames + 2L) * bytes <= 128L << 20);
    }

    [Theory]
    [InlineData("AV1")]
    [InlineData("H.264")]
    public void HigherQualityMultipassOnlyAppliesToReencoding(string codec)
    {
        var settings = new AppSettings { Codec = codec, FrameRate = 60, Resolution = "Native" };
        var live = CaptureArguments.Record(settings, EncoderKind.Nvenc, 3840, 2160, "video", null);
        var export = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 12_000_000, codec: codec);
        var copy = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 0, codec: codec, copyVideo: true);
        Assert.Contains("p7", export);
        Assert.Contains("fullres", export);
        Assert.DoesNotContain("-multipass", live);
        Assert.DoesNotContain("-multipass", copy);
        Assert.Contains("copy", copy);
    }
}

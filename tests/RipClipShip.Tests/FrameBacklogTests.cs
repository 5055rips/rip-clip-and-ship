using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class FrameBacklogTests
{
    [Fact]
    public async Task FullQueueDoesNotWaitForWriterOrRecycleItsActivePicture()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var queue = new FrameBacklog(8, 4, stop.Token);
        var active = queue.RentSlot();
        queue.Post(active, 0);
        var seen = new List<(byte, long)>();
        var writer = Task.Run(() => queue.Drain((picture, pts) =>
        {
            entered.Set();
            resume.Wait(stop.Token);
            seen.Add((picture[0], pts));
        }));
        entered.Wait(stop.Token);
        try
        {
            for (byte i = 1; i <= 100; i++)
            {
                var picture = queue.RentSlot();
                Assert.NotSame(active, picture);
                picture[0] = i;
                queue.Post(picture, i * 1000);
            }
            queue.Post(null, 101000);
            queue.Post(null, 102000);
        }
        finally
        {
            queue.Finish();
            resume.Set();
        }
        await writer;
        Assert.Equal(new (byte, long)[] { (0, 0), (100, 101000), (100, 102000) }, seen);
    }

    [Fact]
    public async Task NextTickReusesRetiredFrameButNeverTheCurrentPicture()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var written = new AutoResetEvent(false);
        var queue = new FrameBacklog(16, 60, stop.Token);
        var writer = Task.Run(() => queue.Drain((_, _) => written.Set()));
        var first = queue.RentSlot();
        queue.Post(first, 0);
        Assert.True(written.WaitOne(2000));
        var second = queue.RentSlot();
        Assert.NotSame(first, second);
        queue.Post(second, 1);
        Assert.True(written.WaitOne(2000));
        Assert.Same(first, queue.RentSlot());
        queue.Finish();
        await writer;
    }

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
        queue.Post(picture, 0);
        entered.Wait(stop.Token);
        picture = queue.RentSlot();
        picture[0] = 2;
        queue.Post(picture, 16_668);
        queue.Post(null, 33_333);
        picture = queue.RentSlot();
        picture[0] = 3;
        queue.Post(picture, 51_000);
        picture = queue.RentSlot();
        picture[0] = 4;
        queue.Finish();
        resume.Set();
        await writer;
        Assert.Equal(new (byte, long)[] { (1, 0), (2, 16_668), (2, 33_333), (3, 51_000) }, frames);
    }

    [Fact]
    public void SaturationKeepsLatestTimestampAndCarriesPictureAcrossRepeats()
    {
        var queue = new FrameBacklog(8, 2, default);
        var first = queue.RentSlot();
        queue.Post(first, 0);
        queue.Post(null, 10);
        Assert.True(queue.Dropped);
        var latest = queue.RentSlot();
        Assert.NotSame(first, latest);
        queue.Post(latest, 20);
        Assert.Same(first, queue.RentSlot());
        queue.Post(null, 30);
        queue.Finish();
        var seen = new List<(byte[], long)>();
        queue.Drain((p, t) => seen.Add((p, t)));
        Assert.Equal(new[] { (latest, 30L) }, seen);
    }

    [Fact]
    public void SaturatedQueueCanBeCancelled()
    {
        using var stop = new CancellationTokenSource();
        var queue = new FrameBacklog(8, 2, stop.Token);
        var frame = new byte[8];
        queue.Post(frame, 0);
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => queue.Post(queue.RentSlot(), 1));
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
    public void HigherQualityMultipassOnlyAppliesToScaledExports(string codec)
    {
        var settings = new AppSettings { Codec = codec, FrameRate = 60, Resolution = "Native" };
        var live = CaptureArguments.Record(settings, EncoderKind.Nvenc, 3840, 2160, "video", null);
        var export = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 12_000_000, codec: codec);
        var copy = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 0, codec: codec, copyVideo: true);
        var fullSize = codec == "AV1"; // At 12 Mbps only AV1 retains native dimensions.
        Assert.Contains(fullSize ? "p4" : "p7", export);
        Assert.Contains(fullSize ? "disabled" : "fullres", export);
        Assert.Equal(!fullSize, export.Contains("-vf"));
        Assert.DoesNotContain("-multipass", live);
        Assert.DoesNotContain("-multipass", copy);
        Assert.Contains("copy", copy);
    }
}

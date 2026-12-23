using RipClipShip.Capture;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public class ExportProgressTests
{
    [Fact]
    public void RetryShowsNewAttemptAndElapsedTime()
    {
        using var job = new DiscordPreparation(new DiscordRequest("test", default, 12, 1, 11, "H.264",
            2000000, 6000000, null, false), "", EncoderKind.Nvenc, "");
        Assert.Contains("Preparing", job.Status(TimeSpan.Zero));
        job.Report(1, 53);
        Assert.Contains("53%", job.Status(TimeSpan.Zero));
        job.Report(2, 8);
        var status = job.Status(TimeSpan.FromSeconds(64));
        Assert.Contains("attempt 2", status);
        Assert.Contains("1:04", status);
        Assert.Contains("8%", status);
        Assert.Equal(2, job.Attempts);
    }

    [Fact]
    public void ProgressChannelReportsMediaTimeWithoutEncodingVideo()
    {
        var ffmpeg = Environment.GetEnvironmentVariable("RIPCLIPSHIP_TEST_FFMPEG");
        if (string.IsNullOrEmpty(ffmpeg)) return;
        var times = new List<long>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        FfmpegRun.Run(ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "sine=duration=1",
            "-f", "null", "-"], stop.Token, times.Add);
        Assert.NotEmpty(times);
        Assert.InRange(times[^1], 990000L, 1010000L);
    }
}

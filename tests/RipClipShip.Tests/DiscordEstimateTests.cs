using RipClipShip.Capture;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public class DiscordEstimateTests
{
    private const long MB = 1024 * 1024;
    private static readonly ClipMetadata Wide = new(300, "av1", [new(0, "Game")], 3440, 1440, 60000d / 1001, 15_884_446);

    [Theory]
    [InlineData(30, 3440, 1440, 60, 12734, "Excellent")]
    [InlineData(60, 2226, 932, 60, 6303, "High")]
    [InlineData(96.516, 2226, 932, 60, 3870, "Moderate")]
    [InlineData(120, 1484, 622, 60, 3087, "Moderate")]
    [InlineData(180, 1484, 622, 60, 2015, "Low")]
    [InlineData(300, 1112, 466, 30, 1158, "VeryLow")]
    public void SameLimitShowsChangesInBitrateAndQuality(double seconds, int width, int height, int fps, int kbps, string quality)
    {
        var estimate = DiscordEstimate.Calculate(Wide, (long)(seconds * 2 * MB), seconds, seconds == 300, 50 * MB, "AV1", true);
        Assert.NotNull(estimate);
        var result = estimate.Value;
        Assert.Equal((width, height), (result.Width, result.Height));
        Assert.Equal(fps, (int)Math.Round(result.Fps));
        Assert.Equal(kbps, result.VideoBits / 1000);
        Assert.Equal(quality, result.Quality.ToString());
    }

    [Fact]
    public void FullCompatibleClipsShowOriginalVideoEvenBelowTheEncodeFloor()
    {
        var original = DiscordEstimate.Calculate(Wide, MB, 300, true, MB, "AV1", true);
        Assert.Equal(new DiscordEstimate(3440, 1440, Wide.FrameRate, Wide.VideoBits, ExportQuality.Original), original);
        Assert.Null(DiscordEstimate.Calculate(Wide, MB, 300, true, MB, "H.264", true));
        Assert.Null(DiscordEstimate.Calculate(Wide, MB, 299, false, MB, "AV1", true));
    }

    [Fact]
    public void MutingCanMakeASmallLimitFeasibleAndDoesNotChargeForAac()
    {
        Assert.Null(DiscordEstimate.Calculate(Wide, 60 * MB, 30, false, MB, "AV1", true));
        var muted = DiscordEstimate.Calculate(Wide, 60 * MB, 30, false, MB, "AV1", false);
        Assert.NotNull(muted);
        Assert.Equal(Bitrate.VideoBitsPerSecond(MB, 30, 0), muted.Value.VideoBits);
    }

    [Fact]
    public void SmallerTrimUsesSelectionBudgetWithoutUpscalingOrIncreasingFrameRate()
    {
        var small = Wide with { Width = 640, Height = 360, FrameRate = 24 };
        var estimate = DiscordEstimate.Calculate(small, 7 * MB, 10, false, 100 * MB, "AV1", true);
        Assert.NotNull(estimate);
        Assert.Equal((640, 360, 24d), (estimate.Value.Width, estimate.Value.Height, estimate.Value.Fps));
        Assert.Equal(Bitrate.VideoBitsPerSecond(7 * MB, 10), estimate.Value.VideoBits);
        Assert.NotEqual(ExportQuality.Original, estimate.Value.Quality);
    }

    [Fact]
    public void EstimateUsesExportCodecAndConstrainsBothAxes()
    {
        var h264 = DiscordEstimate.Calculate(Wide, 199 * MB, 96.516, false, 50 * MB, "H.264", true);
        Assert.NotNull(h264);
        Assert.Equal((1484, 622), (h264.Value.Width, h264.Value.Height));
        var portrait = Wide with { Width = 1080, Height = 1920 };
        var rotated = DiscordEstimate.Calculate(portrait, 199 * MB, 96.516, false, 50 * MB, "H.264", true);
        Assert.NotNull(rotated);
        Assert.Equal((406, 720), (rotated.Value.Width, rotated.Value.Height));
    }
}

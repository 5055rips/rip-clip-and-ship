using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class CaptureIndicatorTests
{
    [Theory]
    [InlineData(true, "Path of Exile 2", "Capturing Path of Exile 2")]
    [InlineData(true, "Path of Exile", "Capturing Path of Exile")]
    [InlineData(true, null, "Capturing gameplay")]
    [InlineData(false, null, "Ready to capture")]
    [InlineData(false, "Previously captured game", "Ready to capture")]
    public void OnlyActiveCaptureShowsGameName(bool running, string? game, string expected)
    {
        var status = CaptureIndicator.Create(running, game);
        Assert.Equal(expected, status.Text);
        Assert.Equal(running, status.Active);
    }

    [Fact]
    public void UnconfiguredWindowsAreIgnored()
    {
        using var watch = new GameWatch([Guid.NewGuid() + ".exe"], TimeSpan.Zero);
        Assert.Equal(0u, watch.RunningId(requireWindow: true));
    }
}

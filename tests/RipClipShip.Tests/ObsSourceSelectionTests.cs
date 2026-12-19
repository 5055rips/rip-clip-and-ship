using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class ObsSourceSelectionTests
{
    [Fact]
    public void WorkingGameCaptureNeverEnablesWindowCapture()
    {
        var sources = new List<string>();
        var notice = ObsSourceSelection.Start(name => { sources.Add(name); return true; },
            () => throw new InvalidOperationException(), default);
        Assert.Null(notice);
        Assert.Equal(new[] { "Game Capture" }, sources);
    }

    [Fact]
    public void FallbackWaitsForGameAndVerifiesWindow()
    {
        var calls = new List<string>();
        var notice = ObsSourceSelection.Start(name => { calls.Add(name); return name == "Window Capture"; },
            () => calls.Add("switch"), default);
        Assert.Equal(new[] { "Game Capture", "switch", "Window Capture" }, calls);
        Assert.Contains("yellow border", notice);
    }

    [Fact]
    public void NoSourceDoesNotStartABlankReplay() =>
        Assert.Throws<InvalidOperationException>(() => ObsSourceSelection.Start(_ => false, () => { }, default));

    [Fact]
    public void StoppingDuringStartupNeverEnablesWindowCapture()
    {
        using var cts = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => ObsSourceSelection.Start(
            _ => { cts.Cancel(); return false; }, () => throw new InvalidOperationException(), cts.Token));
    }
}

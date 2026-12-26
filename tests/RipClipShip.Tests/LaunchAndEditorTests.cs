using Xunit;
using System.Text.Json;

namespace RipClipShip.Tests;

public class LaunchAndEditorTests
{
    [Fact]
    public void LaunchBypassesIntervalButTimerWaitsSixHours()
    {
        var now = DateTime.UtcNow;
        var recent = now.AddMinutes(-1).ToString("o");
        Assert.True(UpdateCheck.Due(recent, now, launch: true));
        Assert.False(UpdateCheck.Due(recent, now));
        Assert.True(UpdateCheck.Due(now.AddHours(-6).ToString("o"), now));
    }

    [Fact]
    public void ExistingSettingsKeepAutoOpenAndOptOutPersists()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.True(settings.AutoOpenEditor);
        settings.AutoOpenEditor = false;
        Assert.False(JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!.AutoOpenEditor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QuietSaveNeverQueuesEditor(bool death)
    {
        var state = new ClipSaveState();
        Assert.True(state.TryBegin(death, 0, 3, false, autoOpen: false));
        Assert.True(state.Active);
        Assert.False(state.NeedsEditor);
        state.Finish("saved.mp4", 30);
        Assert.Empty(state.Deferred);
        Assert.False(state.NeedsEditor);
    }

    [Fact]
    public void DisablingWhileSavingDropsPendingWindowsButKeepsSave()
    {
        var state = new ClipSaveState();
        state.TryBegin(false, 0, 0, false);
        state.Finish("old.mp4", 10);
        state.TryBegin(true, 10, 3, false);
        state.CancelAutoOpen();
        Assert.True(state.Active);
        state.Finish("next.mp4", 10);
        Assert.False(state.NeedsEditor);
        Assert.True(state.TryBegin(false, 20, 0, false));
        Assert.True(state.NeedsEditor);
    }

    [Fact]
    public void TrayReviewJoinsActiveLookupOnce()
    {
        Assert.Equal("Check for updates", TrayUpdateFeedback.MenuText(null));
        Assert.Equal("Review update (v0.2.0)…", TrayUpdateFeedback.MenuText(new("0.2.0", "")));
        var feedback = new TrayUpdateFeedback();
        feedback.Request(true);
        feedback.Request();
        Assert.True(feedback.ReviewRequested);
        Assert.True(feedback.Complete());
        Assert.False(feedback.ReviewRequested);
    }
}

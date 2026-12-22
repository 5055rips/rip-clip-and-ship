using Xunit;

namespace RipClipShip.Tests;

public class TrayUpdateFeedbackTests
{
    [Fact]
    public void BackgroundChecksStaySilentUnlessJoinedFromTray()
    {
        var feedback = new TrayUpdateFeedback();
        Assert.False(feedback.Complete());
        feedback.Request();
        feedback.Request();
        Assert.True(feedback.Pending);
        Assert.True(feedback.Complete());
        Assert.False(feedback.Complete());
        feedback.Request();
        Assert.True(feedback.Complete());
    }

    [Fact]
    public void TrayCommandIsIndependentOfNotificationText()
    {
        Assert.Equal("Check for updates", TrayUpdateFeedback.Command);
        Assert.Equal("You're running the latest version (v1.2.3).", TrayUpdateFeedback.Current("1.2.3"));
        Assert.Equal("Version 1.2.4 is available. Open Settings to review the update.",
            TrayUpdateFeedback.Available("1.2.4"));
    }
}

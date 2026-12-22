using System.Text.Json;
using Xunit;

namespace RipClipShip.Tests;

public class StartupSettingsTests
{
    [Fact]
    public void StartMinimizedIsOptInAndDoesNotRestartRecording()
    {
        var existing = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.False(existing.StartMinimized);
        var saved = JsonSerializer.Serialize(new AppSettings { StartMinimized = true });
        var restored = JsonSerializer.Deserialize<AppSettings>(saved)!;
        Assert.True(restored.StartMinimized);
        Assert.True(existing.SameRecordingAs(restored));
    }
}

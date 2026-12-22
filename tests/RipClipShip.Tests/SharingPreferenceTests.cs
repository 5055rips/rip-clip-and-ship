using System.IO;
using System.Text.Json;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public class SharingPreferenceTests
{
    [Fact]
    public void SavingDiscordExportsIsOptIn()
    {
        Assert.False(JsonSerializer.Deserialize<AppSettings>("{}")!.SaveDiscordExports);
        var enabled = new AppSettings { SaveDiscordExports = true };
        Assert.True(JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(enabled))!.SaveDiscordExports);
        Assert.True(new AppSettings().SameRecordingAs(enabled));
    }

    [Fact]
    public void LibraryIncludesDiscordExportsButNeverAutoDeletesThem()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var name in new[] { "game.mp4", "one-discord.mp4", "two-DISCORD.mp4", ".rip-test.mp4" })
                File.WriteAllText(Path.Combine(folder.FullName, name), "test");
            var clips = ClipStorage.Scan(folder.FullName);
            Assert.Equal(3, clips.Length);
            Assert.Equal(2, clips.Count(c => c.IsDiscordExport));
            Assert.Single(AppHost.SavedClips(folder.FullName));
            Assert.Equal(12L, ClipStorage.Usage(clips).Total);
            var export = clips.First(c => c.IsDiscordExport);
            Assert.Throws<IOException>(() => ClipStorage.Validate(export, automatic: true));
            Assert.False((export with { Label = new("Game", false, Recorded: true) }).Managed);
            Assert.Equal("682.38 MB", ClipStorage.DisplaySize(715530922).Replace(',', '.'));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void ClipboardCacheOnlyExpiresOldGeneratedCopies()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var now = DateTime.UtcNow;
            var fresh = DiscordCopies.Destination(dir.FullName, "sample.mp4", true);
            var old = DiscordCopies.Destination(dir.FullName, "sample.mp4", true);
            var saved = DiscordCopies.Destination(dir.FullName, "sample.mp4", false);
            Assert.Equal("sample-discord.mp4", Path.GetFileName(saved));
            foreach (var file in new[] { fresh, old, saved })
            {
                File.WriteAllText(file, "sample");
                if (file != fresh) File.SetLastWriteTimeUtc(file, now.AddDays(-2));
            }
            DiscordCopies.Sweep(dir.FullName, now);
            Assert.True(File.Exists(fresh));
            Assert.True(File.Exists(saved));
            Assert.False(File.Exists(old));
        }
        finally { dir.Delete(true); }
    }
}

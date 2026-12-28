using System.IO;
using System.Text.Json;
using RipClipShip.Capture;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public sealed class SettingsRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("rcs-settings-");
    private string Main => Path.Combine(_folder.FullName, "settings.json");
    private string Backup => Path.Combine(_folder.FullName, "settings.backup.json");
    private SettingsFiles Store => new(_folder.FullName);
    public void Dispose() => _folder.Delete(true);

    [Fact]
    public void UpdaterRecognizesMinorAndPatchReleases()
    {
        Assert.True(UpdateCheck.IsNewer("0.4.0", "v0.4.1"));
        Assert.False(UpdateCheck.IsNewer("0.4.1", "v0.4.1"));
        Assert.True(UpdateCheck.IsNewer("0.2.3", "v0.3.0"));
        Assert.True(UpdateCheck.IsNewer("0.3.0", "v0.3.1"));
        Assert.False(UpdateCheck.IsNewer("0.3.0", "v0.3.0"));
    }

    [Fact]
    public void RepeatedUpdatesAndSavesLeaveOnlyOneBackup()
    {
        var store = Store;
        store.Load(out var state);
        Assert.Equal(SettingsState.New, state);
        for (var i = 0; i < 12; i++)
        {
            var settings = new AppSettings { DiscordMegabytes = 30 + i, StartMinimized = true };
            store.Save(settings);
            store.BackupForUpdate();
            store.BackupForUpdate();
            Assert.Equal(File.ReadAllText(Main), File.ReadAllText(Backup));
            var before = File.ReadAllText(Backup);
            settings.LastUpdateCheckUtc = DateTime.UtcNow.ToString("o");
            store.Save(settings, preferences: false);
            Assert.Equal(before, File.ReadAllText(Backup));
        }
        Assert.Equal(2, _folder.GetFiles().Length);
        Assert.Equal(41, JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Backup))!.DiscordMegabytes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{broken")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"FrameRate\":\"broken\"}")]
    public void RestoreDoesNotPromoteDamageToBackup(string? damage)
    {
        Store.Save(new AppSettings { Codec = "AV1", StartMinimized = true, BufferSeconds = 90 });
        var good = File.ReadAllText(Backup);
        if (damage == null) File.Delete(Main);
        else File.WriteAllText(Main, damage);
        Assert.Throws<IOException>(() => Store.Save(new AppSettings(), preferences: false));
        Assert.Throws<IOException>(() => Store.BackupForUpdate());
        var saved = Store.Load(out var state);
        Assert.Equal(SettingsState.Restored, state);
        Assert.Equal(good, File.ReadAllText(Main));
        Assert.Equal(good, File.ReadAllText(Backup));
        Assert.True(saved.StartMinimized);
        Assert.Equal(90, saved.BufferSeconds);
        Assert.Equal("AV1", saved.Codec);
    }

    [Fact]
    public void OldSettingsAreBackedUpBeforeMigrationAndNewFieldsGetDefaults()
    {
        const string original = """{"Resolution":"4K","Hotkey":"Ctrl+F8","Codec":"AV1","WatchedProcesses":["Mine.exe"],"SaveFolder":"D:\\Replays","DiscordMegabytes":37,"StartMinimized":true,"Microphone":true,"RecordDiscord":true}""";
        File.WriteAllText(Main, original);
        var prefs = Store.Load(out var state);
        Assert.Equal(SettingsState.Loaded, state);
        Assert.Equal(original, File.ReadAllText(Backup));
        Assert.True(prefs.AutoOpenEditor);
        Assert.Equal("2160p", prefs.Resolution);
        Assert.Equal("H.264", prefs.ForEncoder(false).Codec);
        Assert.Equal("AV1", prefs.ForEncoder(true).Codec);
        Store.Save(prefs);
        var restored = Store.Load(out _);
        Assert.Equal("AV1", restored.Codec);
        Assert.Equal("Ctrl+F8", restored.Hotkey);
        Assert.Equal("Mine.exe", Assert.Single(restored.WatchedProcesses));
        Assert.Equal(@"D:\Replays", restored.SaveFolder);
        Assert.Equal(37, restored.DiscordMegabytes);
        Assert.True(restored.StartMinimized && restored.Microphone && restored.RecordDiscord);
    }

    [Fact]
    public void InvalidCopiesAreLeftAloneUntilExplicitSetup()
    {
        File.WriteAllText(Main, "damaged");
        File.WriteAllText(Backup, "bad backup");
        Store.Load(out var state);
        Assert.Equal(SettingsState.Invalid, state);
        Assert.Equal("damaged", File.ReadAllText(Main));
        Assert.Equal("bad backup", File.ReadAllText(Backup));
        Store.Save(new AppSettings { Hotkey = "Ctrl+F10" });
        Assert.Equal("Ctrl+F10", Store.Load(out state).Hotkey);
        Assert.Equal(SettingsState.Loaded, state);
    }

    [Fact]
    public void LockedPrimaryDoesNotResetOrChangePreferences()
    {
        Store.Save(new AppSettings { BufferSeconds = 66 });
        var good = File.ReadAllText(Backup);
        using (File.Open(Main, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => Store.Load(out _));
            var error = Record.Exception(() => Store.Save(new AppSettings()));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.Equal(good, File.ReadAllText(Main));
        Assert.Equal(good, File.ReadAllText(Backup));
        Assert.Equal(2, _folder.GetFiles().Length);
    }

    [Theory]
    [InlineData(EncoderKind.Nvenc, "NVIDIA")]
    [InlineData(EncoderKind.Amf, "AMD")]
    [InlineData(EncoderKind.Qsv, "Intel")]
    public void ExportHistoryIncludesFallbackWithoutBreakingOlderRecords(EncoderKind encoder, string name)
    {
        var details = ClipExport.DescribeExport(encoder, "AV1", false, true);
        var history = new ShareHealth(false, 0, 1, 10, 20, 500, null, 1, details);
        Assert.Contains(name, history.ToString());
        Assert.Contains("retried with CPU decoding", history.ToString());
        Assert.DoesNotContain("retried", ClipExport.DescribeExport(encoder, "AV1", true, false));
        Assert.NotNull(JsonSerializer.Deserialize<ShareHealth>("""{"Original":true,"Bytes":10}"""));
    }
}

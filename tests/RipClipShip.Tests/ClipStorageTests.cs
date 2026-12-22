using System.IO;
using System.Text.Json;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public class ClipStorageTests
{
    private static readonly DateTime Now = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static LibraryClip Clip(int days, int gb, bool locked = false, bool recorded = true) =>
        new($"{days}.mp4", gb * 1_000_000_000L, Now.AddDays(-days), days.ToString(),
            new ClipLabel("Game", false, locked, recorded));

    [Fact]
    public void DriveMeterReportsSaveVolumeAndHandlesUnavailablePaths()
    {
        var space = DriveSpace.Read(Path.GetTempPath());
        Assert.True(space.HasValue);
        Assert.True(space.Value.Capacity > 0);
        Assert.InRange(space.Value.Free, 0L, space.Value.Capacity);
        Assert.Null(DriveSpace.Read(""));
        Assert.Null(DriveSpace.Read(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));
        var sample = new DriveSpace(1000, 350);
        Assert.Equal(65d, ClipStorage.LimitPercent(sample.Used, sample.Capacity));
    }

    [Fact]
    public void LimitMeterUsesAllLibraryBytesAndClampsAtCapacity()
    {
        var clips = new[] { Clip(9, 4, recorded: false), Clip(4, 3), Clip(1, 2, locked: true) };
        var usage = ClipStorage.Usage(clips);
        Assert.Equal(9_000_000_000L, usage.Total);
        Assert.Equal(45d, ClipStorage.LimitPercent(usage.Total, new CleanupRules(true).Capacity));
        Assert.Equal(100d, ClipStorage.LimitPercent(usage.Total, 1_000_000_000));
        Assert.Equal(0d, ClipStorage.LimitPercent(0, 20_000_000_000));
    }

    [Fact]
    public void LimitMeterShowsOlderClipWithoutMakingItEligibleForCleanup()
    {
        var clips = new[] { Clip(60, 1, recorded: false) with { Bytes = 715_530_922 } };
        var rules = new CleanupRules(true, 20, true);
        Assert.Equal(3.57765461, ClipStorage.LimitPercent(ClipStorage.Usage(clips).Total, rules.Capacity), 8);
        Assert.Empty(rules.Plan(clips, Now));
    }

    [Fact]
    public void UsageIncludesOlderClipsEvenWhenCleanupCannotTouchThem()
    {
        var old = Clip(40, 3, recorded: false);
        Assert.Equal((3_000_000_000L, 0L, 0L), ClipStorage.Usage([old]));
        var clips = new[] { old, Clip(1, 2, locked: true), Clip(2, 1) };
        Assert.Equal((6_000_000_000L, 2_000_000_000L, 3_000_000_000L), ClipStorage.Usage(clips));
        Assert.Empty(new CleanupRules(true, 3, true).Plan(clips, Now));
    }

    [Fact]
    public void SizeIncludesProtectedAndStopsAtLimit()
    {
        var old = Clip(8, 2);
        var next = Clip(5, 3);
        var items = new[] { Clip(1, 4), Clip(10, 10, true), next, old, Clip(3, 6), Clip(45, 10, recorded: false) };
        Assert.Equal(new[] { old, next }, new CleanupRules(true).Plan(items, Now));
        Assert.Empty(new CleanupRules(true, 25).Plan(items, Now));
        Assert.Empty(new CleanupRules().Plan(items, Now));
    }

    [Fact]
    public void AgeAndSizeAreIndependentAndKeepNewestEvenIfOld()
    {
        var old = Clip(41, 1);
        var mid = Clip(30, 5);
        var newest = Clip(29, 30);
        var items = new[] { newest, old, mid, Clip(43, 1, true) };
        Assert.Equal(new[] { old }, new CleanupRules(LimitAge: true).Plan(items, Now));
        Assert.Equal(new[] { old, mid }, new CleanupRules(true, 20, true).Plan(items, Now));
        Assert.Empty(new CleanupRules(true, 1, true, 1).Plan([newest], Now));
    }

    [Fact]
    public void ConsentDelayPersistsAndOlderDataIsNotEligible()
    {
        var rules = new CleanupRules(true, StartUtc: Now.AddDays(1));
        var saved = JsonSerializer.Deserialize<CleanupRules>(JsonSerializer.Serialize(rules))!;
        Assert.False(saved.Due(Now));
        Assert.True(saved.Due(Now.AddDays(1)));
        Assert.False(new CleanupRules(true).Due(Now));
        Assert.False(JsonSerializer.Deserialize<AppSettings>("{}")!.Cleanup.Enabled);
        Assert.False(JsonSerializer.Deserialize<ClipLabel>("""{"Game":"Game","Death":true}""")!.Recorded);
        Assert.Empty(new CleanupRules(true, -1).Plan([Clip(1, 1), Clip(2, 1)], Now));
    }

    [Fact]
    public void RevalidateIdentityAndProtectionBeforeRecycling()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "sample.mp4");
            File.WriteAllText(path, "sample");
            var unknown = LibraryClip.Read(path);
            Assert.Throws<IOException>(() => ClipStorage.Validate(unknown, true));
            var known = unknown.SetLabel(new("Game", true, Recorded: true));
            ClipStorage.Validate(known, true);
            known.SetLabel(known.Label with { Protected = true });
            Assert.Throws<IOException>(() => ClipStorage.Validate(known, true));
            Assert.Throws<IOException>(() => ClipStorage.Validate(known, false));
            File.AppendAllText(path, "changed");
            Assert.Throws<IOException>(() => ClipStorage.Validate(known, false));
        }
        finally { folder.Delete(true); }
    }
}

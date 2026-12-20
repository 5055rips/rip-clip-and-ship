using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public sealed class ObsPortableTests : IDisposable
{
    private readonly string _parent = Directory.CreateTempSubdirectory("ripclipship-obs-").FullName;
    private string Root => Path.Combine(_parent, "obs-test");

    public void Dispose() => Directory.Delete(_parent, recursive: true);

    [Fact]
    public async Task PublishesCompletePortableTreeAndIgnoresAbandonedStaging()
    {
        var abandoned = Directory.CreateDirectory(Path.Combine(_parent, ".obs-old")).FullName;
        var existing = Path.Combine(abandoned, "keep.txt");
        File.WriteAllText(existing, "keep");
        var fractions = new List<double>();
        await Install(Archive(), report: fraction =>
        {
            fractions.Add(fraction);
            Assert.Equal(fraction == 1, Directory.Exists(Root));
        });

        Assert.True(ObsPortable.IsInstalledAt(Root));
        Assert.True(File.Exists(Path.Combine(Root, "portable_mode.txt")));
        Assert.True(Directory.Exists(Path.Combine(Root, "empty")));
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.Equal(fractions.OrderBy(f => f), fractions);
        Assert.Contains(fractions, f => f > 0 && f < 1);
        Assert.Equal(1, fractions.Last());
        Assert.Equal(2, Directory.GetFileSystemEntries(_parent).Length);

        File.Delete(Path.Combine(Root, "core", "win-capture", "win-capture.dll"));
        Assert.False(ObsPortable.IsInstalledAt(Root));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public async Task WrongSizeOrDigestNeverReachesExtraction(int sizeDelta, bool corruptHash)
    {
        var bytes = Archive();
        var hash = corruptHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(bytes));
        await Assert.ThrowsAsync<InvalidDataException>(() => ObsPortable.InstallFromStreamAsync(
            new MemoryStream(bytes), Root, bytes.Length + sizeDelta, hash,
            new Reporter(f => Assert.True(f <= 0.8)), CancellationToken.None));
        Assert.Empty(Directory.GetFileSystemEntries(_parent));
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData(@"bin\..\..\escape.txt")]
    [InlineData(@"data/../../escape.txt")]
    [InlineData(@"\escape.txt")]
    [InlineData(@"C:\escape.txt")]
    [InlineData("bin/64bit/obs64.exe:stream")]
    [InlineData("data/.. /escape.txt")]
    [InlineData("data/alias.")]
    public async Task UnsafePathsRejectWholeArchive(string name)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(Archive(zip => zip.CreateEntry(name))));
        Assert.Empty(Directory.GetFileSystemEntries(_parent));
    }

    [Theory]
    [InlineData((int)FileAttributes.ReparsePoint)]
    [InlineData(unchecked((int)0xa1ff0000))]
    public async Task RejectsLinkEntries(int attributes)
    {
        var bytes = Archive(zip => zip.CreateEntry("link").ExternalAttributes = attributes);
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(bytes));
        Assert.Empty(Directory.GetFileSystemEntries(_parent));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bin/64bit/obs64.exe")]
    [InlineData("core/obs-websocket/obs-websocket.dll")]
    [InlineData("core/win-capture/data/graphics-hook64.dll")]
    public async Task MissingOrEmptyComponentsPreventPublication(string? omit)
    {
        var bytes = Archive(omit: omit, emptyExe: omit == null);
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(bytes));
        Assert.Empty(Directory.GetFileSystemEntries(_parent));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationCleansUpAndAllowsRetry(bool duringExtraction)
    {
        using var cts = new CancellationTokenSource();
        var bytes = Archive();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Install(bytes, fraction =>
        {
            if (!duringExtraction || fraction > 0.8)
                cts.Cancel();
        }, cts.Token));
        Assert.Empty(Directory.GetFileSystemEntries(_parent));
        await Install(bytes);
        Assert.True(ObsPortable.IsInstalledAt(Root));
    }

    [Fact]
    public async Task ExistingFilesAreNeverReplaced()
    {
        Directory.CreateDirectory(Root);
        var file = Path.Combine(Root, "portable_mode.txt");
        File.WriteAllText(file, "keep");
        await Assert.ThrowsAsync<IOException>(() => Install(Archive()));
        Assert.Equal("keep", File.ReadAllText(file));
        Assert.Single(Directory.GetFileSystemEntries(Root));
        Assert.Single(Directory.GetFileSystemEntries(_parent));
    }

    [Fact]
    public async Task StatusRecognizesOlderCopiesButIgnoresNewerAndUnrelatedFolders()
    {
        var approved = Path.Combine(_parent, "obs-" + ObsPortable.Version);
        Assert.Equal(PortableState.Missing, ObsPortable.Inspect(approved).State);
        await Install(Archive());
        Directory.Move(Root, Path.Combine(_parent, "obs-99.0.0"));
        Directory.CreateDirectory(Path.Combine(_parent, "obs-31.0.0"));
        Assert.Equal(PortableState.Missing, ObsPortable.Inspect(approved).State);
        await Install(Archive());
        Directory.Move(Root, Path.Combine(_parent, "obs-32.0.0"));
        var status = ObsPortable.Inspect(approved);
        Assert.Equal(PortableState.Outdated, status.State);
        Assert.Equal("32.0.0", status.Previous);
        Assert.Equal("Update OBS", status.Action);
        Directory.CreateDirectory(approved);
        Assert.Equal(PortableState.Damaged, ObsPortable.Inspect(approved).State);
        Assert.Equal("Repair OBS", ObsPortable.Inspect(approved).Action);
    }

    [Fact]
    public async Task UpgradeRetiresOnlyOlderPackagesAfterVerification()
    {
        var approved = Path.Combine(_parent, "obs-" + ObsPortable.Version);
        var older = Path.Combine(_parent, "obs-32.0.0");
        var newer = Path.Combine(_parent, "obs-99.0.0");
        await Install(Archive());
        Directory.Move(Root, older);
        await Install(Archive());
        Directory.Move(Root, newer);
        Directory.CreateDirectory(Path.Combine(older, "replays"));
        File.WriteAllText(Path.Combine(older, "replays", "keep.mp4"), "keep");
        await Install(Archive());
        Assert.Throws<InvalidDataException>(() => ObsPortable.Publish(Root, approved, true, _ => false));
        Assert.True(ObsPortable.IsInstalledAt(older));
        ObsPortable.Publish(Root, approved, true, ObsPortable.IsInstalledAt);
        Assert.True(ObsPortable.IsInstalledAt(approved));
        Assert.True(ObsPortable.IsInstalledAt(newer));
        Assert.False(Directory.Exists(older));
        Assert.Single(Directory.GetFiles(_parent, "keep.mp4", SearchOption.AllDirectories));
        Assert.Equal(2, Directory.GetFiles(_parent, "obs64.exe", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task RepairRestoresOriginalOnFailureThenAcceptsVerifiedPackage()
    {
        var approved = Path.Combine(_parent, "obs-" + ObsPortable.Version);
        await Install(Archive());
        Directory.Move(Root, approved);
        File.Delete(Path.Combine(approved, "bin", "64bit", "obs.dll"));
        var keep = Path.Combine(approved, "keep.txt");
        File.WriteAllText(keep, "keep");
        await Install(Archive());
        Assert.Throws<InvalidDataException>(() => ObsPortable.Publish(Root, approved, true, _ => false));
        Assert.Equal("keep", File.ReadAllText(keep));
        Assert.False(ObsPortable.IsInstalledAt(approved));
        ObsPortable.Publish(Root, approved, true, ObsPortable.IsInstalledAt);
        Assert.True(ObsPortable.IsInstalledAt(approved));
        Assert.Single(Directory.GetFiles(_parent, "keep.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public void UpdaterKeepsSummaryAndRelevantWarnings()
    {
        var notes = "Faster copies.\r\n\r\nAdditional details.\r\n\r\n![preview](test.png)\r\n\r\nImportant: Back up first.";
        Assert.Equal("Faster copies." + Environment.NewLine + Environment.NewLine + "Important: Back up first.",
            UpdateCheck.Summary(notes, "0.1.30"));
        var legacy = "Faster copies.\n\nIf you use v0.1.20 or earlier, choose Later.";
        Assert.Equal("Faster copies.", UpdateCheck.Summary(legacy, "0.1.30"));
        Assert.Contains("choose Later", UpdateCheck.Summary(legacy, "0.1.20"));
        Assert.True(UpdateCheck.Summary(new string('a', 400), "0.1.30").Length <= 220);
    }

    private Task Install(byte[] bytes, Action<double>? report = null, CancellationToken cancel = default) =>
        ObsPortable.InstallFromStreamAsync(new MemoryStream(bytes), Root, bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)), new Reporter(report), cancel);

    private sealed class Reporter(Action<double>? report) : IProgress<(double Fraction, string Status)>
    {
        public void Report((double Fraction, string Status) value) => report?.Invoke(value.Fraction);
    }

    private static byte[] Archive(Action<ZipArchive>? extra = null, string? omit = null, bool emptyExe = false)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("empty/");
            foreach (var file in new[] { "bin/64bit/obs64.exe", "bin/64bit/obs.dll",
                "core/win-capture/win-capture.dll", "core/obs-websocket/obs-websocket.dll",
                "core/win-wasapi/win-wasapi.dll", "core/win-capture/data/graphics-hook64.dll",
                "core/win-capture/data/inject-helper64.exe" })
            {
                if (file == omit)
                    continue;
                using var output = zip.CreateEntry(file).Open();
                if (!emptyExe || !file.EndsWith(".exe"))
                    output.WriteByte(1);
            }
            extra?.Invoke(zip);
        }
        return stream.ToArray();
    }
}

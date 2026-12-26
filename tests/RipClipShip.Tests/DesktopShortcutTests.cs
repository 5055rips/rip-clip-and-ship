using System.IO;
using Xunit;

namespace RipClipShip.Tests;

public sealed class DesktopShortcutTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("RcsShortcut").FullName;
    private DesktopShortcut App => new(folder, Environment.ProcessPath!, folder);

    [Fact]
    public void DeferInGameAndRememberDeclineAcrossLaunches()
    {
        Assert.False(App.ShouldOffer(true));
        Assert.True(App.ShouldOffer(false));
        App.Remember();
        Assert.False(App.ShouldOffer(false));
        Assert.False(File.Exists(App.Link));
    }

    [Fact]
    public void CreateOnceDetectExistingAndRemoveWithoutReprompt()
    {
        App.Create();
        App.Create();
        Assert.True(App.Exists);
        Assert.False(App.ShouldOffer(false));
        App.Remove();
        Assert.False(File.Exists(App.Link));
        Assert.False(App.ShouldOffer(false));
        App.Create();
        Assert.True(App.Exists);
    }

    [Fact]
    public void DifferentTargetIsNeverDeletedOrOverwritten()
    {
        App.Create();
        var other = new DesktopShortcut(folder, typeof(DesktopShortcut).Assembly.Location, folder);
        Assert.False(other.Exists);
        other.Remove();
        Assert.Throws<IOException>(() => other.Create());
        Assert.True(App.Exists);
    }

    [Fact]
    public void StartupIsOptInAndIndependentOfDesktopShortcut()
    {
        var startup = new DesktopShortcut(Path.Combine(folder, "Startup"), Environment.ProcessPath!, folder);
        Assert.False(startup.Exists);
        App.Create();
        startup.SetStartup(true);
        Assert.True(startup.Exists);
        startup.SetStartup(false);
        Assert.False(startup.Exists);
        Assert.True(App.Exists);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartupRecognizesEarlierInstallAndRepairsOnlyMissingTargets(bool moved)
    {
        var links = Path.Combine(folder, "Startup");
        string Install(string name)
        {
            var app = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, name)).FullName, "RipClipShip.exe");
            File.WriteAllText(app, name);
            return app;
        }
        var original = Install("previous");
        var old = new DesktopShortcut(links, original, folder);
        var current = new DesktopShortcut(links, Install("current"), folder);
        old.SetStartup(true);
        if (moved) File.Delete(original);
        Assert.True(current.StartupEnabled);
        current.RepairMovedStartup();
        current.SetStartup(true);
        Assert.True(current.StartupEnabled);
        Assert.Equal(moved, current.Exists);
        Assert.Single(Directory.GetFiles(links, "*.lnk"));
        current.SetStartup(false);
        Assert.False(File.Exists(current.Link));
        current.RepairMovedStartup();
        Assert.False(current.StartupEnabled);
        current.SetStartup(true);
        Assert.True(current.Exists);
    }

    [Fact]
    public void UnrelatedStartupTargetIsPreserved()
    {
        App.Create();
        var path = Path.Combine(folder, "RipClipShip.exe");
        File.WriteAllText(path, "test");
        var current = new DesktopShortcut(folder, path, folder);
        Assert.False(current.StartupEnabled);
        current.RepairMovedStartup();
        current.SetStartup(false);
        Assert.Throws<IOException>(() => current.SetStartup(true));
        Assert.True(App.Exists);
    }

    public void Dispose() => Directory.Delete(folder, true);
}

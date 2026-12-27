using System.IO;
using System.Runtime.CompilerServices;
using RipClipShip.Export;
using RipClipShip.Ui;
using Xunit;

namespace RipClipShip.Tests;

public class LibraryViewTests
{
    [ModuleInitializer]
    internal static void IsolateMetadata()
    {
        var folder = Directory.CreateTempSubdirectory("rcs-test-labels-");
        LibraryClip.Root = folder.FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { folder.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
    }

    [Fact]
    public void SavedViewSurvivesRestartAndRejectsOffscreenBounds()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(folder.FullName, "view.json");
            var view = new LibraryView(2, 1, "Game", 12, 14, 900, 540, false);
            view.Write(file);
            Assert.Equal(view, LibraryView.Read(file));
            Assert.True(view.Fits(new(0,0,1200,700)));
            Assert.False(view.Fits(new(0,0,800,600)));
            File.WriteAllText(file, "{");
            Assert.Null(LibraryView.Read(file));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void RenameKeepsProtectionAndCannotOverwriteAnotherClip()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var a = Path.Combine(folder.FullName, "sample.mp4");
            var b = Path.Combine(folder.FullName, "taken.mp4");
            File.WriteAllText(a, "a"); File.WriteAllText(b, "b");
            var clip = LibraryClip.Read(a).SetLabel(new("Game", true, true, true));
            clip.StoreHealth(".health", "recording");
            foreach(var invalid in new[]{"..", "../escape", "NUL", "taken", "bad-discord"})
                Assert.Throws<IOException>(() => clip.Rename(invalid));
            var renamed = clip.Rename("Boss fight.mp4");
            Assert.Equal(clip.Label, LibraryClip.Read(renamed.Path).Label);
            Assert.Equal("recording", renamed.ReadHealth<string>(".health"));
            Assert.Equal("a", File.ReadAllText(renamed.Path));
            Assert.Equal("b", File.ReadAllText(b));
            Assert.False(File.Exists(a));
        }
        finally { folder.Delete(true); }
    }
}

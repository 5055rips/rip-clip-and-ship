using System.IO;
using RipClipShip.Capture;
using Xunit;

namespace RipClipShip.Tests;

public class ObsHookTests
{
    [Fact]
    public void MatchingVersionStillReplacesADifferentHookFile()
    {
        var root = Directory.CreateTempSubdirectory("ripclipship-hook-").FullName;
        try
        {
            var source = Path.Combine(root, "source");
            var shared = Path.Combine(root, "shared");
            var backup = Path.Combine(root, "backup");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(shared);
            foreach (var name in new[] { "graphics-hook64.dll", "graphics-hook32.dll", "obs-vulkan64.json", "obs-vulkan32.json" })
            {
                File.WriteAllText(Path.Combine(source, name), "portable-" + name);
                File.WriteAllText(Path.Combine(shared, name), "older-" + name);
            }

            Assert.True(ObsHook.Ensure(source, shared, backup));
            Assert.Equal("portable-graphics-hook64.dll", File.ReadAllText(Path.Combine(shared, "graphics-hook64.dll")));
            Assert.Equal("older-graphics-hook64.dll", File.ReadAllText(Path.Combine(backup, "graphics-hook64.dll")));

            ObsHook.RestoreIfIdle(shared, backup);
            Assert.Equal("older-graphics-hook64.dll", File.ReadAllText(Path.Combine(shared, "graphics-hook64.dll")));
            Assert.False(Directory.Exists(backup));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

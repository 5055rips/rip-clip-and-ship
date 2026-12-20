using System.IO;
using RipClipShip.Capture;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public class LibraryClipTests
{
    [Theory]
    [InlineData("Path of Exile 2", "", "PathOfExileSteam", "Path of Exile 2")]
    [InlineData("", @"C:\Games\Path of Exile\PathOfExile.exe", "PathOfExile", "Path of Exile")]
    [InlineData("", "", "PathOfExileSteam", "Uncategorized")]
    [InlineData("", "", "AnotherGame", "AnotherGame")]
    public void ResolveGame(string title, string folder, string process, string expected) =>
        Assert.Equal(expected, LibraryClip.GameName(title, folder, process));

    [Fact]
    public void BulkRecycleOnlyTouchesExactSelection()
    {
        var dir = Directory.CreateTempSubdirectory("rcs-library-");
        try
        {
            var files = new[] { "abc 1.mp4", "abc 2.mp4", "abc 2-discord.mp4", "abc 2.jpg", "abc 3.mp4" }
                .Select(n => Path.Combine(dir.FullName, n)).ToArray();
            foreach (var file in files) File.WriteAllText(file, "demo");
            Assert.Throws<IOException>(() => ClipFiles.Recycle([files[0], files[3]], IntPtr.Zero));
            Assert.All(files, path => Assert.True(File.Exists(path)));
            ClipFiles.Recycle(files[..2], IntPtr.Zero);
            Assert.All(files[..2], path => Assert.False(File.Exists(path)));
            Assert.All(files[2..], path => Assert.True(File.Exists(path)));
        }
        finally { dir.Delete(true); }
    }

    [NvencFact]
    public async Task SecondLoadNeedsNoDecoderAndReplacementInvalidatesCache()
    {
        var dir = Directory.CreateTempSubdirectory("rcs-preview-");
        var path = Path.Combine(dir.FullName, "clip.mp4");
        var ffmpeg = NvencFactAttribute.Ffmpeg;
        LibraryClip? clip = null;
        try
        {
            FfmpegRun.Run(ffmpeg, ["-v", "error", "-nostdin", "-f", "lavfi", "-i",
                "testsrc2=s=320x180:r=30:d=2", "-c:v", "h264_nvenc", path]);
            clip = LibraryClip.Read(path);
            Assert.Equal(LibraryClip.Unknown, clip.Label.Game);
            var first = await clip.Preview(ffmpeg, FfmpegLocator.ProbeBeside(ffmpeg), default);
            var second = await LibraryClip.Read(path).Preview("", null, default);
            Assert.Equal(first.Jpeg, second.Jpeg);
            Assert.InRange(second.Duration, 1.8, 2.2);
            File.AppendAllText(path, "changed");
            Assert.NotEqual(clip.Key, LibraryClip.Read(path).Key);
        }
        finally
        {
            clip?.ClearPreview();
            dir.Delete(true);
        }
    }
}

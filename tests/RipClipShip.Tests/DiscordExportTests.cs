using System.IO;
using RipClipShip.Capture;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public class DiscordExportTests
{
    [Fact]
    public void FullCopyKeepsVideoAndMixesOnlyCheckedTracks()
    {
        var args = CaptureArguments.Fit("in.mp4", "out.part", EncoderKind.None, 0, [2, 0], copyVideo: true);
        Assert.Equal("copy", Option(args, "-c:v"));
        Assert.Equal("aac", Option(args, "-c:a"));
        Assert.Equal("[0:a:2][0:a:0]amix=inputs=2:duration=longest:normalize=0[a]", Option(args, "-filter_complex"));
        Assert.Contains("[a]", args);
        Assert.DoesNotContain("-vf", args);
        Assert.DoesNotContain("-b:v", args);
        Assert.DoesNotContain("-bsf:v", args);
        Assert.Equal("mp4", Option(args, "-f"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoChecksMeansMuteButUnknownTracksUseOptionalDefault(bool copy)
    {
        var muted = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 2_000_000, [], copyVideo: copy);
        Assert.Contains("-an", muted);
        Assert.DoesNotContain("-c:a", muted);
        Assert.DoesNotContain("-filter_complex", muted);
        Assert.DoesNotContain(muted, arg => arg.StartsWith("0:a:"));
        var fallback = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 2_000_000, null, copyVideo: copy);
        Assert.Contains("0:a:0?", fallback);
        Assert.DoesNotContain("-an", fallback);
        var single = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 2_000_000, [1], copyVideo: copy);
        Assert.Contains("0:a:1", single);
        Assert.DoesNotContain("0:a:0?", single);
        Assert.Equal(copy ? "copy" : "aac", Option(single, "-c:a"));
    }

    [Theory]
    [InlineData(0, 2.75, "2.750")]
    [InlineData(1.125, 4.5, "3.375")]
    public void PartialCutsNeverCopyAcrossKeyframes(double start, double end, string duration)
    {
        var args = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 3_000_000, [0], start, end, copyVideo: true);
        Assert.Equal("h264_nvenc", Option(args, "-c:v"));
        Assert.Equal(duration, Option(args, "-t"));
        if (start > 0)
            Assert.Equal("1.125", Option(args, "-ss"));
        Assert.DoesNotContain("copy", args);
        Assert.Contains("hq", args);
        Assert.Contains("qres", args);
    }

    [Fact]
    public void MutingFreesTheAacBudgetAndRetriesStopAtTheFloor()
    {
        const long cap = 1_000_000;
        Assert.False(Bitrate.CanFit(cap, 30));
        Assert.True(Bitrate.CanFit(cap, 30, 0));
        Assert.Equal(Bitrate.DiscordAudioBits,
            Bitrate.VideoBitsPerSecond(cap, 10, 0) - Bitrate.VideoBitsPerSecond(cap, 10));
        var first = Bitrate.RetryVideoBits(2_000_000, Bitrate.DiscordAudioBits, cap, 2 * cap);
        Assert.InRange(first, 800_000L, 950_000L);
        var floor = Bitrate.RetryVideoBits(first, Bitrate.DiscordAudioBits, cap, 10 * cap);
        Assert.Equal(Bitrate.MinimumVideoBits, floor);
        Assert.Equal(0L, Bitrate.RetryVideoBits(floor + 999, 0, cap, cap + 1));
    }

    [Fact]
    public void ImpossiblePartialExportRejectsBeforeEncodingOrTouchingExistingFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var master = Path.Combine(root.FullName, "game.mp4");
            var dest = Path.Combine(root.FullName, "game-discord.mp4");
            File.WriteAllText(master, "original");
            File.WriteAllText(dest, "earlier export");
            var error = Assert.Throws<FfmpegException>(() => ClipExport.Fit("unused", EncoderKind.None,
                master, dest, 1_000_000, 30, endSeconds: 30, sourceDurationSeconds: 31));
            Assert.Contains("Shorten", error.Message);
            Assert.Equal("original", File.ReadAllText(master));
            Assert.Equal("earlier export", File.ReadAllText(dest));
            Assert.Equal(2, root.GetFiles().Length);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void TightBudgetsCapBothAxesAndCadenceWithoutUpscaling()
    {
        var args = CaptureArguments.Fit("in", "out", EncoderKind.Amf, 1_500_000);
        Assert.Equal("h264_amf", Option(args, "-c:v"));
        var filter = Option(args, "-vf");
        Assert.Contains("min(source_fps,30)", filter);
        Assert.Contains("min(iw,960)", filter);
        Assert.Contains("min(ih,540)", filter);
        Assert.Contains("force_original_aspect_ratio=decrease:force_divisible_by=2", filter);
        Assert.Equal((720, 60), Bitrate.DiscordPicture(3_500_000, av1: false));
        Assert.Equal((1080, 60), Bitrate.DiscordPicture(3_600_000, av1: true));
        Assert.DoesNotContain("-vf", CaptureArguments.Fit("in", "out", EncoderKind.Qsv, 20_000_000));
    }

    [Fact]
    public void ProxyCapUsesExistingRangeConversionAndRoundsDownToEven()
    {
        var original = CaptureArguments.Preview("in", "out", EncoderKind.Nvenc, true);
        var small = CaptureArguments.Preview("in", "out", EncoderKind.Nvenc, true, maxHeight: 721);
        Assert.Equal("scale=in_range=tv:out_range=pc", Option(original, "-vf"));
        Assert.Equal("scale=w=-2:h='min(ih,720)':in_range=tv:out_range=pc", Option(small, "-vf"));
        Assert.Equal("p1", Option(small, "-preset"));
        Assert.DoesNotContain("-multipass", small);
    }

    private static string Option(IReadOnlyList<string> args, string name)
    {
        var index = args.ToList().IndexOf(name);
        Assert.InRange(index, 0, args.Count - 2);
        return args[index + 1];
    }
}

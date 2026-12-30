using System.IO;
using RipClipShip.Capture;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public class DiscordExportTests
{
    [Theory]
    [InlineData("H.264", 20000000)]
    [InlineData("AV1", 12000000)]
    public void FullResolutionNvencUsesSinglePassWithOptionalCudaDecode(string codec, long bits)
    {
        var gpu = CaptureArguments.Fit("input", "out", EncoderKind.Nvenc, bits, [0], 1, 2, codec, gpuDecode: true);
        Assert.Equal("p4", Option(gpu, "-preset"));
        Assert.Equal("disabled", Option(gpu, "-multipass"));
        Assert.Equal("cuda", Option(gpu, "-hwaccel_output_format"));
        Assert.DoesNotContain("-pix_fmt", gpu);
        Assert.DoesNotContain("-vf", gpu);
        var cpu = CaptureArguments.Fit("input", "out", EncoderKind.Nvenc, bits, [0], 1, 2, codec);
        Assert.DoesNotContain("-hwaccel", cpu);
        Assert.Equal("yuv420p", Option(cpu, "-pix_fmt"));
        Assert.Equal("p4", Option(cpu, "-preset"));
        var smaller = CaptureArguments.Fit("input", "out", EncoderKind.Nvenc, bits - 1, codec: codec, gpuDecode: true);
        Assert.Contains("-vf", smaller);
        Assert.DoesNotContain("-hwaccel", smaller);
        Assert.Equal("p7", Option(smaller, "-preset"));
        var copy = CaptureArguments.Fit("input", "out", EncoderKind.Nvenc, bits, codec: codec, copyVideo: true, gpuDecode: true);
        Assert.DoesNotContain("-hwaccel", copy);
        Assert.DoesNotContain("-preset", copy);
    }

    [Theory]
    [InlineData(EncoderKind.Amf, "H.264", 20000000, "h264_amf", "d3d11va", "d3d11")]
    [InlineData(EncoderKind.Amf, "AV1", 12000000, "av1_amf", "d3d11va", "d3d11")]
    [InlineData(EncoderKind.Qsv, "H.264", 20000000, "h264_qsv", "qsv", "qsv")]
    [InlineData(EncoderKind.Qsv, "AV1", 12000000, "av1_qsv", "qsv", "qsv")]
    public void NativeExportsKeepTheEncoderAndAudioOnDecodeFallback(EncoderKind encoder,
        string codec, long bits, string name, string decoder, string format)
    {
        var amd = encoder == EncoderKind.Amf;
        var option = amd ? "-quality" : "-preset";
        IReadOnlyList<string> Build(bool gpu) =>
            CaptureArguments.Fit("in", "out", encoder, bits, [0, 2], 1, 3, codec, gpuDecode: gpu);
        var attempts = 0;
        var useGpu = ClipExport.RunEncodePass(true, default, Build, args =>
        {
            Assert.Equal(name, Option(args, "-c:v"));
            Assert.Equal(amd ? "balanced" : "medium", Option(args, option));
            Assert.Equal("1.000", Option(args, "-ss"));
            Assert.Equal("2.000", Option(args, "-t"));
            Assert.Contains("[0:a:0][0:a:2]", Option(args, "-filter_complex"));
            Assert.DoesNotContain("-vf", args);
            if (++attempts == 1)
            {
                Assert.Equal(decoder, Option(args, "-hwaccel"));
                Assert.Equal(format, Option(args, "-hwaccel_output_format"));
                Assert.DoesNotContain("-pix_fmt", args);
                throw new FfmpegException("Decoder unavailable");
            }
            Assert.DoesNotContain("-hwaccel", args);
            Assert.DoesNotContain("-init_hw_device", args);
            Assert.Equal(amd ? "yuv420p" : "nv12", Option(args, "-pix_fmt"));
        });
        Assert.Equal(2, attempts);
        Assert.False(useGpu);
        var scaled = CaptureArguments.Fit("in", "out", encoder, bits - 1, codec: codec, gpuDecode: true);
        Assert.Contains("-vf", scaled);
        Assert.DoesNotContain("-hwaccel", scaled);
        Assert.Equal(amd ? "quality" : "slow", Option(scaled, option));
        var copy = CaptureArguments.Fit("in", "out", encoder, bits, codec: codec, copyVideo: true, gpuDecode: true);
        Assert.Equal("copy", Option(copy, "-c:v"));
        Assert.DoesNotContain("-hwaccel", copy);
        Assert.DoesNotContain(option, copy);
    }

    [Fact]
    public void CancelledAndSoftwareExportsNeverRetry()
    {
        using var stop = new CancellationTokenSource();
        int calls = 0;
        IReadOnlyList<string> Build(bool gpu) =>
            CaptureArguments.Fit("in", "out", EncoderKind.Qsv, 24000000, gpuDecode: gpu);
        Assert.Throws<OperationCanceledException>(() => ClipExport.RunEncodePass(true, stop.Token, Build, _ =>
        {
            calls++;
            stop.Cancel();
            throw new FfmpegException("Stopped");
        }));
        Assert.Throws<FfmpegException>(() => ClipExport.RunEncodePass(false, default, Build, _ =>
        {
            calls++;
            throw new FfmpegException("Encoder unavailable");
        }));
        Assert.Equal(2, calls);
    }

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
        Assert.Contains("fullres", args);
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
        Assert.Contains("sqrt(518400/(iw*ih))", filter);
        Assert.Contains("min(1,min(540/ih", filter);
        Assert.Contains("4096/iw", filter);
        Assert.Equal((720, 60), Bitrate.DiscordPicture(3_500_000, av1: false));
        Assert.Equal((1080, 60), Bitrate.DiscordPicture(3_600_000, av1: true));
        Assert.DoesNotContain("-vf", CaptureArguments.Fit("in", "out", EncoderKind.Qsv, 20_000_000));
    }

    [Fact]
    public void SuperUltrawideTrimMatchesEstimateAndKeepsFifteenSeconds()
    {
        const long mb = 1024 * 1024;
        var source = new ClipMetadata(90.218, "h264", [], 3840, 1080, 60);
        var estimate = DiscordEstimate.Calculate(source, 32 * mb, 15, false, 20 * mb, "H.264", true)!.Value;
        Assert.Equal((2716, 764), (estimate.Width, estimate.Height));
        var args = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, estimate.VideoBits, [0], 30, 45);
        Assert.Equal("30.000", Option(args, "-ss"));
        Assert.Equal("15.000", Option(args, "-t"));

        // Run the actual scaler without requiring an NVIDIA device.
        var ff = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        if (!File.Exists(ff)) return;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var output = Path.Combine(folder.FullName, "test.mp4");
            FfmpegRun.Run(ff, ["-v", "error", "-f", "lavfi", "-i", "color=size=3840x1080:rate=2:duration=15",
                "-vf", Option(args, "-vf"), "-c:v", "mpeg4", output]);
            var info = AudioTracks.Inspect(ff, FfmpegLocator.ProbeBeside(ff), output);
            Assert.Equal((estimate.Width, estimate.Height), (info.Width, info.Height));
            Assert.Equal(15, info.Duration, 2);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(624, 624, 624)]
    [InlineData(0, 0, 0)]
    [InlineData(624, 0, 0)]
    [InlineData(624, 702, 0)]
    [InlineData(1920, 1920, 0)]
    public void OnlySymmetricBlackEdgesAreRemoved(int left, int right, int expected)
    {
        const int width = 3840;
        var sample = new byte[width * SideBars.Rows];
        for (int y = 0; y < SideBars.Rows; y++)
            Array.Fill(sample, (byte)80, y * width + left, width - left - right);
        sample[1] = 255;
        Assert.Equal(expected, SideBars.Measure(sample, width));
    }

    [Fact]
    public void CroppedVideoCannotBypassFiltersEvenWhenItFits()
    {
        var args = CaptureArguments.Fit("in", "out", EncoderKind.Nvenc, 25_000_000,
            copyVideo: true, gpuDecode: true, sideCrop: 624);
        Assert.Equal("crop=iw-1248:ih:624:0", Option(args, "-vf"));
        Assert.Equal("h264_nvenc", Option(args, "-c:v"));
        Assert.DoesNotContain("-hwaccel", args);
        var request = new DiscordRequest("in", new FileStamp(100, 1), 15, 0, 15,
            "H.264", 200, 100, null, true, SideCrop: 624);
        Assert.False(request.Direct);
    }

    [Fact]
    public void SideBarsAreMeasuredBeforeScalingAndNeverUpscaled()
    {
        var ff = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        if (!File.Exists(ff)) return;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(folder.FullName, "wide.mp4");
            var output = Path.Combine(folder.FullName, "crop.mp4");
            FfmpegRun.Run(ff, ["-v", "error", "-f", "lavfi", "-i", "color=white:size=1296x540:rate=5:duration=3",
                "-vf", "pad=1920:540:312:0:black", "-c:v", "mpeg4", file]);
            var probe = FfmpegLocator.ProbeBeside(ff);
            var info = AudioTracks.Inspect(ff, probe, file);
            var edge = SideBars.Detect(ff, file, info, default);
            Assert.Equal(312, edge);
            var args = CaptureArguments.Fit(file, output, EncoderKind.Nvenc, 10_000_000, sideCrop: edge);
            FfmpegRun.Run(ff, ["-v", "error", "-i", file, "-vf", Option(args, "-vf"), "-c:v", "mpeg4", output]);
            var cropped = AudioTracks.Inspect(ff, probe, output);
            Assert.Equal((1296, 540), (cropped.Width, cropped.Height));
            Assert.Equal(3, cropped.Duration, 2);
        }
        finally { folder.Delete(true); }
    }

    private static string Option(IReadOnlyList<string> args, string name)
    {
        var index = args.ToList().IndexOf(name);
        Assert.InRange(index, 0, args.Count - 2);
        return args[index + 1];
    }
}

using System.IO;
using System.IO.Compression;
using Xunit;
using RipClipShip.Capture;
using RipClipShip.Death;
using RipClipShip.Export;
using RipClipShip.Hotkey;

namespace RipClipShip.Tests;

// Hardware tests must never look green just because the developer's local
// FFmpeg path doesn't exist on a runner.
public sealed class NvencFactAttribute : FactAttribute
{
    public static string Ffmpeg => Environment.GetEnvironmentVariable("RIPCLIPSHIP_TEST_FFMPEG") ?? "";

    public NvencFactAttribute()
    {
        if (!File.Exists(Ffmpeg) || FfmpegLocator.ProbeBeside(Ffmpeg) == null)
            Skip = "Set RIPCLIPSHIP_TEST_FFMPEG to the pinned ffmpeg.exe on an NVENC test host.";
    }
}

public class BitrateTests
{
    [Fact]
    public void DiscordSizeLeavesRoomForAacAndContainer()
    {
        var video = Bitrate.VideoBitsPerSecond(20L * 1024 * 1024, 30);
        Assert.Equal(5_017_012, video);
        Assert.Equal(23L * 1024 * 1024, Bitrate.ShareBudget(50L * 1024 * 1024, 23L * 1024 * 1024));
        Assert.Equal(50L * 1024 * 1024, Bitrate.ShareBudget(50L * 1024 * 1024, 320L * 1024 * 1024));
        Assert.Equal(50L * 1024 * 1024, Bitrate.ShareBudget(50L * 1024 * 1024, 0));
    }

    [Fact]
    public void Medium1080IsTwelveMegabits()
    {
        Assert.Equal(12, Bitrate.PresetMbps("Medium", "1080p"));
        Assert.Equal(32, Bitrate.PresetMbps("High", "1440p"));
        Assert.Equal(48, Bitrate.PresetMbps("High", "2160p"));
        Assert.Equal(1080, Bitrate.OutputHeight("2160p", 1080));
        Assert.Equal(2160, Bitrate.OutputHeight("2160p", 2160));
        Assert.Equal("modest", Bitrate.LoadLabel(1080, 60));
        Assert.Equal("higher", Bitrate.LoadLabel(1440, 60));
        Assert.Equal("high", Bitrate.LoadLabel(2160, 60));
        Assert.Contains("stays 1080p", Bitrate.ResolutionNote("2160p", 1920, 1080));
        var picture = Bitrate.Picture("Low", "AV1", "2160p", 60, 3440, 1440, 300, true);
        Assert.Contains("Low at 4K", picture);
        Assert.Contains("AV1", picture);
        Assert.Contains("3440×1440 at 6 Mbps", picture);
        var wide = Bitrate.Picture("High", "H.264", "Native", 120, 5120, 1440, 300, false);
        Assert.Contains("4096×1152 at 41 Mbps", wide);
        Assert.Contains("compressed video and audio", wide);
        Assert.Contains("32:9", wide);
        Assert.Equal("16:9", Bitrate.Aspect(1920, 1080));
        Assert.Contains("3840×1080 at 32 Mbps", Bitrate.Picture("High", "H.264", "1080p", 60, 5120, 1440, 300, false));
        Assert.Equal(7, Bitrate.Av1Mbps(12));
        Assert.Equal(12, Bitrate.Av1Mbps(20));
        var guide = Bitrate.Choices("Medium", "AV1", "1080p", 60, av1Available: true);
        Assert.Contains("51 MB", guide);
        Assert.Contains("87 MB", guide);
        Assert.Contains("H.264", guide);
        Assert.DoesNotContain("Mbps", guide);
        Assert.Contains("108 MB", Bitrate.Choices("Medium", "H.264", "1080p", 120, av1Available: false));
        Assert.DoesNotContain("AV1", Bitrate.Choices("Medium", "H.264", "1080p", 60, av1Available: false));
    }

    [Fact]
    public void RecordArgumentsNameTheDiscordTrack()
    {
        var settings = new AppSettings { GameVolume = 100, MicrophoneVolume = 80, RecordDiscord = true };
        SettingsStore.Normalize(settings);
        var args = CaptureArguments.Record(settings, EncoderKind.Nvenc, 1920, 1080, @"\\.\pipe\frame", @"\\.\pipe\mic", @"\\.\pipe\game", @"\\.\pipe\discord");
        Assert.Contains("title=Game", args);
        Assert.Contains("title=Microphone", args);
        Assert.Contains("title=Discord", args);
        Assert.Contains(@"\\.\pipe\discord", args);
        Assert.Contains("nut", args);
        Assert.Contains("passthrough", args);
        Assert.Contains("0:v:0", args);
        Assert.DoesNotContain("rawvideo", args);
        Assert.DoesNotContain("cfr", args);
        var probeAt = args.ToList().IndexOf("-probesize");
        Assert.True(probeAt >= 0 && int.Parse(args[probeAt + 1]) > 1920 * 1080);
        Assert.DoesNotContain("-use_wallclock_as_timestamps", args);
        Assert.Contains("passthrough", CaptureArguments.Fit("in.mp4", "out.mp4", EncoderKind.Nvenc, 2_000_000));
        Assert.DoesNotContain(args, arg => arg.Contains("fps=60", StringComparison.Ordinal));
        Assert.Contains("12000k", args);
        Assert.Contains("ll", args);
        Assert.Contains("h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=0", args);
        Assert.DoesNotContain(args, arg => arg.Contains("ddagrab", StringComparison.Ordinal));
        Assert.DoesNotContain("wasapi", args);
        var cpu = CaptureArguments.Record(settings, EncoderKind.Amf, 1920, 1080, @"\\.\pipe\frame", null, @"\\.\pipe\game", null);
        Assert.Contains(cpu, arg => arg.Contains("h264_amf", StringComparison.Ordinal));
        Assert.Contains(cpu, arg => arg.Contains("h264_metadata=colour_primaries=1", StringComparison.Ordinal));
        settings.Codec = "AV1";
        var av1 = CaptureArguments.Record(settings, EncoderKind.Nvenc, 1920, 1080, @"\\.\pipe\frame", null, @"\\.\pipe\game", null);
        Assert.Contains(av1, arg => arg.Contains("av1_nvenc", StringComparison.Ordinal));
        Assert.Contains("frag_every_frame+empty_moov+default_base_moof", av1);
        Assert.Contains("-flush_packets", av1);
        Assert.Contains("-delay", av1);
        Assert.Contains("7000k", av1);
        Assert.Contains("hq", av1);
        Assert.Contains("-spatial-aq", av1);
        Assert.DoesNotContain(av1, arg => arg.Contains("h264_", StringComparison.Ordinal));
        var share = CaptureArguments.Fit("in.mp4", "out.mp4", EncoderKind.Nvenc, 2_000_000, codec: "AV1");
        Assert.Contains("p7", share);
        Assert.Contains("vbr", share);
        Assert.Contains("fullres", share);
        var fit = CaptureArguments.Fit("in.mp4", "out.mp4", EncoderKind.Qsv, 2_000_000, codec: "AV1");
        Assert.Contains(fit, arg => arg.Contains("av1_qsv", StringComparison.Ordinal));
        var still = ClipExport.Still("clip.mp4");
        Assert.Contains("pipe:1", still);
        Assert.Contains("mjpeg", still);
        Assert.Contains(still, arg => arg.Contains("min(1920", StringComparison.Ordinal));
        Assert.Contains("1", still);
        Assert.DoesNotContain(still, arg => arg.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));
        var remux = CaptureArguments.Remux("in.ts", "out.mp4", ["Game", "Microphone", "Discord"]);
        Assert.Contains("-map", remux);
        Assert.Contains("0", remux);
        Assert.Contains("title=Game", remux);
        Assert.Contains("title=Microphone", remux);
        Assert.Contains("title=Discord", remux);
    }

    [NvencFact]
    public void SavedClipKeepsNamedAudioTracks()
    {
        var ffmpeg = NvencFactAttribute.Ffmpeg;
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        var folder = Directory.CreateTempSubdirectory("rip-named-tracks-").FullName;
        var source = Path.Combine(folder, "live.frag.mp4");
        var saved = Path.Combine(folder, "saved.mp4");
        FfmpegRun.Run(ffmpeg,
        [
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "lavfi", "-i", "testsrc=size=320x240:rate=30:duration=1",
            "-f", "lavfi", "-i", "sine=f=440:d=1",
            "-f", "lavfi", "-i", "sine=f=880:d=1",
            "-f", "lavfi", "-i", "sine=f=220:d=1",
            "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:a",
            "-c:v", "h264_nvenc", "-c:a", "aac",
            "-metadata:s:a:0", "title=Game",
            "-metadata:s:a:1", "title=Microphone",
            "-metadata:s:a:2", "title=Discord",
            "-f", "mp4", "-movflags", "frag_every_frame+empty_moov+default_base_moof",
            source,
        ]);
        ClipExport.Remux(ffmpeg, File.ReadAllBytes(source), saved, fragmentedMp4: true, ["Game", "Microphone", "Discord"]);
        var tracks = AudioTracks.Read(probe, saved);
        Assert.Equal(["Game", "Microphone", "Discord"], tracks.Select(track => track.Title).ToArray());
        Assert.Throws<IOException>(() => ClipExport.Remux(ffmpeg, File.ReadAllBytes(source), saved, fragmentedMp4: true));
        Directory.Delete(folder, recursive: true);
    }

    [NvencFact]
    public void ClockTimeSurvivesAStallInTheFrameStream()
    {
        var ffmpeg = NvencFactAttribute.Ffmpeg;
        var folder = Path.Combine(Path.GetTempPath(), "rip-clock-nut");
        Directory.CreateDirectory(folder);
        var nut = Path.Combine(folder, "stall.nut");
        var encoded = Path.Combine(folder, "stall.mp4");
        var frame = new byte[320 * 240 * 3 / 2];
        var mux = new NutMux(320, 240, 60);
        using (var file = File.Create(nut))
        {
            mux.WriteHeader(file);
            mux.WriteFrame(file, frame, 0);
            mux.WriteFrame(file, frame, 16_667);
            mux.WriteFrame(file, frame, 500_000);
        }

        FfmpegRun.Run(ffmpeg,
        [
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "nut", "-probesize", (320 * 240 * 3 / 2 * 8 + 65536).ToString(), "-analyzeduration", "0", "-i", nut,
            "-c:v", "h264_nvenc", "-bf", "0", "-fps_mode", "passthrough",
            encoded,
        ]);
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        using var process = FfmpegRun.Start(probe,
        [
            "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", encoded,
        ], redirectStdout: true);
        var text = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds));
        Assert.InRange(seconds, 0.45, 0.60);
    }

    [NvencFact]
    public void NutFramesKeepTheChosenRateAndEveryPicture()
    {
        var ffmpeg = NvencFactAttribute.Ffmpeg;
        var folder = Path.Combine(Path.GetTempPath(), "rip-clock-nut");
        Directory.CreateDirectory(folder);
        var nut = Path.Combine(folder, "rate.nut");
        var encoded = Path.Combine(folder, "rate.mp4");
        const int width = 640;
        const int height = 360;
        const int frames = 60;
        var frame = new byte[width * height * 3 / 2];
        new Random(2).NextBytes(frame);
        var mux = new NutMux(width, height, 60);
        using (var file = File.Create(nut))
        {
            mux.WriteHeader(file);
            for (var i = 0; i < frames; i++)
            {
                frame[0] = (byte)i;
                mux.WriteFrame(file, frame, i * 1_000_000L / 60);
            }
        }

        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        Assert.Equal(frames, PacketCount(probe, nut));

        // Same short probe the recorder uses. The encoder still has to see 60 fps.
        using (var process = FfmpegRun.Start(ffmpeg,
        [
            "-hide_banner", "-loglevel", "info", "-y",
            "-f", "nut", "-probesize", (width * height * 3 / 2 * 8 + 65536).ToString(), "-analyzeduration", "0", "-i", nut,
            "-c:v", "av1_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "cbr",
            "-b:v", "8000k", "-maxrate", "8000k", "-bufsize", "8000k", "-bf", "0",
            "-fps_mode", "passthrough", encoded,
        ], redirectStdout: false))
        {
            var log = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
            Assert.Contains("60 fps", log);
            Assert.DoesNotContain("1000k fps", log);
        }

        Assert.Equal(frames, PacketCount(probe, encoded));
        using var rate = FfmpegRun.Start(probe,
        [
            "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=bit_rate", "-of", "csv=p=0", encoded,
        ], redirectStdout: true);
        var text = rate.StandardOutput.ReadToEnd();
        rate.StandardError.ReadToEnd();
        rate.WaitForExit();
        Assert.True(long.TryParse(text.Trim(), out var bits));
        Assert.True(bits > 3_000_000, "video bitrate was " + bits);
    }

    private static int PacketCount(string probe, string path)
    {
        using var process = FfmpegRun.Start(probe,
        [
            "-v", "error", "-select_streams", "v:0", "-count_packets",
            "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", path,
        ], redirectStdout: true);
        var text = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(int.TryParse(text.Trim(), out var count));
        return count;
    }

    [Fact]
    public void BufferBytesFollowsTheRecordingBitrate()
    {
        var bytes = Bitrate.BufferBytes(12_000_000, 300);
        Assert.Equal((12_000_000 + Bitrate.RecordAudioBits) / 8 * 300, bytes);
    }
}

public class StudioBlackTests
{
    [Fact]
    public void FlatBlackIsBlankAndALitFrameIsNot()
    {
        var frame = new byte[64 * 64 * 3 / 2];
        WindowCapture.FillStudioBlack(frame, 64, 64);
        Assert.True(WindowCapture.IsStudioBlack(frame, 64, 64));
        Array.Clear(frame);
        Assert.True(WindowCapture.IsStudioBlack(frame, 64, 64));
        Array.Fill(frame, (byte)80, 0, 64 * 64);
        Assert.False(WindowCapture.IsStudioBlack(frame, 64, 64));
    }
}

public class FrameSizeTests
{
    [Theory]
    [InlineData(5120, 1440, 0, "H.264", 4096, 1152)]
    [InlineData(7680, 2160, 1440, "H.264", 4096, 1152)]
    [InlineData(5120, 1440, 1080, "H.264", 3840, 1080)]
    [InlineData(5120, 1440, 0, "AV1", 5120, 1440)]
    [InlineData(3440, 1440, 0, "H.264", 3440, 1440)]
    public void CaptureFitsBothEncoderAndUserLimits(int w, int h, int cap, string codec, int ew, int eh)
    {
        Assert.True(FrameSize.TryFit(w, h, cap, out var width, out var height, FrameSize.EncoderLimit(codec)));
        Assert.Equal((ew, eh), (width, height));
    }

    [Theory]
    [InlineData(2560, 1440, 1080, 1920, 1080)]
    [InlineData(1920, 1080, 1080, 1920, 1080)]
    [InlineData(3440, 1440, 1080, 2580, 1080)]
    [InlineData(1921, 1080, 1080, 1920, 1080)]
    [InlineData(2560, 1440, 0, 2560, 1440)]
    public void HeightCapKeepsEvenDimensions(int sw, int sh, int max, int ew, int eh)
    {
        Assert.True(FrameSize.TryFit(sw, sh, max, out var w, out var h));
        Assert.Equal(ew, w);
        Assert.Equal(eh, h);
    }
}

public class DownloadProgressTests
{
    [Fact]
    public void ShowsReceivedTotalAndSpeed()
    {
        var text = new DownloadProgress(42_000_000, 150_000_000, 8_000_000).Text;
        Assert.Equal("40 MB of 143 MB (28%) · 7.6 MB/s", text);
        Assert.Equal(0.28, new DownloadProgress(42_000_000, 150_000_000, 0).Fraction, 2);
    }
}

public class WindowGrabTests
{
    [Fact]
    public void CropsAWindowedGameAndLeavesTheRestOfTheMonitorOut()
    {
        Assert.True(WindowGrab.TryCrop(80, 60, 1601, 901, 0, 0, 3440, 1440, out var crop));
        Assert.Equal(new GrabRect(80, 60, 1600, 900), crop);
    }

    [Fact]
    public void FullscreenGameStaysTheWholeMonitor()
    {
        Assert.False(WindowGrab.TryCrop(0, 0, 3440, 1440, 0, 0, 3440, 1440, out _));
        Assert.False(WindowGrab.TryCrop(2, 2, 3436, 1436, 0, 0, 3440, 1440, out _));
        Assert.True(WindowGrab.TryRegion(0, 0, 3440, 1440, 0, 0, 3440, 1440, out var region));
        Assert.Equal(new GrabRect(0, 0, 3440, 1440), region);
        Assert.True(WindowGrab.FillsMonitor(3440, 1440, 3440, 1440));
        Assert.True(WindowGrab.FillsMonitor(3432, 1432, 3440, 1440));
        Assert.False(WindowGrab.FillsMonitor(1920, 1000, 1920, 1080));
        Assert.False(WindowGrab.FillsMonitor(1280, 720, 3440, 1440));
    }

    [Fact]
    public void OverlapIgnoresAWindowThatMissesTheGame()
    {
        Assert.True(WindowGrab.Overlaps(0, 0, 1920, 1080, 100, 100, 400, 300));
        Assert.False(WindowGrab.Overlaps(0, 0, 1920, 1080, 2000, 0, 400, 300));
        Assert.False(WindowGrab.Overlaps(0, 0, 1920, 1080, 1900, 0, 40, 20));
    }

    [Fact]
    public void FollowsTheMonitorTheGameIsOn()
    {
        MonitorSpan[] monitors = [new(0, 0, 3440, 1440), new(3440, 0, 1920, 1080)];
        Assert.Equal(1, WindowGrab.MonitorFor(3600, 100, 1280, 720, monitors, 0));
        Assert.True(WindowGrab.TryCrop(3600, 101, 1280, 720, 3440, 0, 1920, 1080, out var crop));
        Assert.Equal(new GrabRect(160, 100, 1280, 720), crop);
    }
}

public class DeathLineTests
{
    [Theory]
    [InlineData("2026/12/16 19:51:17 498095578 3ef23181 [INFO Client 101948] : DrGoon__Dingle has been slain.")]
    [InlineData("2026/12/16 19:51:17 498095578 3ef23181 [INFO Client 101948] : DrGoon__Dingle has committed suicide.")]
    public void ParsesTheClientDeathLine(string line)
    {
        Assert.True(DeathLine.TryParse(line, out var name));
        Assert.Equal("DrGoon__Dingle", name);
        Assert.True(DeathLine.Matches(line, out var matched));
        Assert.Equal("DrGoon__Dingle", matched);
    }

    [Theory]
    [InlineData("2026/09/14 10:28:14 414638421 3ef23348 [INFO Client 28092] : You have died 1 time.")]
    [InlineData("2026/12/17 16:16:45 571623468 3ef23181 [INFO Client 128272] $KosisOfChayula: i ripd again :(")]
    [InlineData("2026/12/17 16:17:44 571682562 3ef23181 [INFO Client 128272] $DroidRebellion: dying and having no gold is big rip")]
    [InlineData("2026/12/16 19:51:17 498095578 3ef23181 [INFO Client 101948] Viper Napuatzi: You will fall before us!")]
    public void IgnoresCountersChatAndDialogue(string line)
    {
        Assert.False(DeathLine.TryParse(line, out _));
    }
}

public class HotkeyTests
{
    [Fact]
    public void ParsesCtrlAltF9()
    {
        Assert.True(GlobalHotkey.TryParse("Ctrl+Alt+F9", out var mods, out var key));
        Assert.Equal(3u, mods);
        Assert.Equal(0x78u, key);
    }

    [Fact]
    public void RejectsABareKey()
    {
        Assert.False(GlobalHotkey.TryParse("F9", out _, out _));
    }
}

public class Mp4RingTests
{
    [Fact]
    public void KeepsTheInitAndTheLatestFragments()
    {
        var ring = new Mp4Ring(2, 50_000_000);
        ring.Append(Box("ftyp", 8));
        ring.Append(Box("moov", 16));
        for (var i = 0; i < 4; i++)
        {
            ring.Append(Box("moof", 8));
            ring.Append(Box("mdat", 32));
        }

        var snap = ring.Snapshot().Bytes();
        Assert.Equal("ftyp", Name(snap, 0));
        Assert.Equal(3, Count(snap, "moof"));
        Assert.InRange(ring.DurationSeconds, 2, 3);
    }

    [Fact]
    public void KeepsTheLatestSecondsWhenEveryFrameIsAFragment()
    {
        var ring = new Mp4Ring(2, 50_000_000);
        ring.Append(Movie(1000, 1));
        for (var second = 0; second <= 3; second++)
            ring.Append(Frame(1, second * 1000));

        Assert.Equal(3, Count(ring.Snapshot().Bytes(), "moof"));
        Assert.InRange(ring.DurationSeconds, 1.9, 2.05);
        Assert.Equal(3, ring.LatestSeconds);
    }

    [Fact]
    public void SnapshotLeavesOutAFrameThatHasNotFinished()
    {
        var ring = new Mp4Ring(5, 50_000_000);
        ring.Append(Box("ftyp", 8));
        ring.Append(Box("moov", 16));
        ring.Append(Box("moof", 8));
        ring.Append(Box("mdat", 16));
        ring.Append(Box("moof", 8));
        Assert.Equal(1, Count(ring.Snapshot().Bytes(), "moof"));
    }

    [Fact]
    public void RolloverKeepsKeyframesAndACompleteSessionClock()
    {
        var ring = new Mp4Ring(2, 1_000_000);
        ring.Append(Movie(1000, 1));
        for (var i = 0; i <= 10; i++)
        {
            var pair = Sample(i * 500, i % 2 == 0);
            ring.Append(pair.AsSpan(0, pair.Length - 1));
            Assert.Equal(Math.Max(0, i - 1) * 0.5, ring.LatestSeconds);
            ring.Append(pair.AsSpan(pair.Length - 1));
            ring.Append(Frame(2, i * 24000));
        }
        Assert.Equal(5, ring.LatestSeconds);
        Assert.Equal(2, ring.DurationSeconds);
        var cut = ring.Snapshot(4.25);
        Assert.Equal(4, cut.LatestSeconds);
        Assert.Equal(6, Count(cut.Bytes(), "moof")); // 3 pictures + 3 audio
        var original = cut.Bytes();
        ring.Append(Sample(5500, false));
        Assert.Equal(1.5, ring.DurationSeconds);
        Assert.Equal(7, Count(ring.Snapshot().Bytes(), "moof")); // starts at 4.0, not the 3.5 delta frame
        for (var i = 6; i <= 12; i++)
            ring.Append(Sample(i * 1000, true));
        Assert.Equal(original, cut.Bytes());
    }

    private static byte[] Sample(int time, bool key)
    {
        var tfhd = Payload("tfhd", 12, 4, 1);
        Be(tfhd, 8, 0x20020);
        Be(tfhd, 16, 0x01010000);
        var trun = Payload("trun", key ? 16 : 12, 4, 1);
        Be(trun, 8, key ? 5 : 1);
        if (key)
            Be(trun, 20, 0x02000000);
        return [.. Wrap("moof", Wrap("traf", tfhd, Payload("tfdt", 8, 4, time), trun)), .. Box("mdat", 32)];
    }

    private static byte[] Movie(int timescale, int trackId) =>
        Wrap("moov",
            Wrap("trak",
                Payload("tkhd", 24, 12, trackId),
                Wrap("mdia",
                    Payload("mdhd", 20, 12, timescale),
                    Payload("hdlr", 12, 8, "vide"))));

    private static byte[] Frame(int trackId, int time)
    {
        var moof = Wrap("moof",
            Wrap("traf",
                Payload("tfhd", 8, 4, trackId),
                Payload("tfdt", 8, 4, time)));
        var mdat = Box("mdat", 16);
        var both = new byte[moof.Length + mdat.Length];
        Buffer.BlockCopy(moof, 0, both, 0, moof.Length);
        Buffer.BlockCopy(mdat, 0, both, moof.Length, mdat.Length);
        return both;
    }

    private static byte[] Wrap(string type, params byte[][] children)
    {
        var size = 8;
        foreach (var child in children)
            size += child.Length;
        var box = new byte[size];
        Be(box, 0, size);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        var at = 8;
        foreach (var child in children)
        {
            Buffer.BlockCopy(child, 0, box, at, child.Length);
            at += child.Length;
        }

        return box;
    }

    private static byte[] Payload(string type, int body, int valueAt, int value)
    {
        var box = new byte[8 + body];
        Be(box, 0, box.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        Be(box, 8 + valueAt, value);
        return box;
    }

    private static byte[] Payload(string type, int body, int valueAt, string value)
    {
        var box = new byte[8 + body];
        Be(box, 0, box.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        System.Text.Encoding.ASCII.GetBytes(value).CopyTo(box, 8 + valueAt);
        return box;
    }

    private static void Be(byte[] data, int offset, int value)
    {
        data[offset] = (byte)(value >> 24);
        data[offset + 1] = (byte)(value >> 16);
        data[offset + 2] = (byte)(value >> 8);
        data[offset + 3] = (byte)value;
    }

    private static byte[] Box(string type, int size)
    {
        var box = new byte[size];
        box[0] = (byte)(size >> 24);
        box[1] = (byte)(size >> 16);
        box[2] = (byte)(size >> 8);
        box[3] = (byte)size;
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        return box;
    }

    private static string Name(byte[] data, int offset) => System.Text.Encoding.ASCII.GetString(data, offset + 4, 4);

    private static int Count(byte[] data, string type)
    {
        var found = 0;
        var offset = 0;
        while (offset + 8 <= data.Length)
        {
            var size = (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
            if (size < 8 || offset + size > data.Length)
                break;
            if (Name(data, offset) == type)
                found++;
            offset += size;
        }

        return found;
    }
}

public class TsRingTests
{
    [Fact]
    public void KeepsTheLastSecondsAndStartsWithTheProgramTable()
    {
        var ring = new TsRing(2, 50_000_000);
        ring.Append(Packet(0, psi: Section(0x00, Program())));
            ring.Append(Packet(0x100, psi: Section(0x02, Map())));
        for (var second = 0; second <= 3; second++)
        {
            ring.Append(Video(0x100, second * 90_000L, keyframe: true));
            ring.Append(Video(0x100, -1, keyframe: false));
        }

        var snap = ring.Snapshot().Bytes();
        Assert.True(snap.Length >= TsRing.PacketSize);
        Assert.Equal(0, snap.Length % TsRing.PacketSize);
        Assert.Equal(0x47, snap[0]);
        Assert.Equal(0, TsRing.Pid(snap));
        Assert.InRange(ring.DurationSeconds, 1, 2.05);
        Assert.Equal(3, ring.LatestSeconds);
        Assert.Equal(2, ring.Snapshot(2.5).LatestSeconds);
    }

    [Fact]
    public void TsRolloverPreservesSplitPacketsAndOldSnapshots()
    {
        var ring = new TsRing(2, 1_000_000);
        ring.Append(Packet(0, Section(0, Program())));
        ring.Append(Packet(0x100, Section(2, Map())));
        for (var i = 0; i <= 9; i++)
        {
            var packet = Video(0x100, ((1L << 33) - 90000 + i * 45000L) % (1L << 33), i % 2 == 0);
            ring.Append(packet.AsSpan(0, 73));
            ring.Append(packet.AsSpan(73));
        }
        Assert.Equal(4, ring.LatestSeconds, 5);
        var clip = ring.Snapshot(3.1);
        var before = clip.Bytes();
        Assert.Equal(5 * TsRing.PacketSize, before.Length);
        ring.Append(Packet(0, Section(0, new byte[10])));
        Assert.Equal(before, clip.Bytes());
    }

    private static byte[] Packet(int pid, byte[] psi)
    {
        var packet = new byte[TsRing.PacketSize];
        packet[0] = 0x47;
        packet[1] = (byte)(0x40 | ((pid >> 8) & 0x1F));
        packet[2] = (byte)pid;
        packet[3] = 0x10;
        packet[4] = 0x00;
        psi.CopyTo(packet, 5);
        return packet;
    }

    private static byte[] Video(int pid, long pts, bool keyframe)
    {
        var packet = new byte[TsRing.PacketSize];
        packet[0] = 0x47;
        packet[1] = (byte)(0x40 | ((pid >> 8) & 0x1F));
        packet[2] = (byte)pid;
        var offset = 4;
        if (keyframe)
        {
            packet[3] = 0x30;
            packet[4] = 1;
            packet[5] = 0x40;
            offset = 6;
        }
        else
        {
            packet[3] = 0x10;
        }

        packet[offset++] = 0x00;
        packet[offset++] = 0x00;
        packet[offset++] = 0x01;
        packet[offset++] = 0xE0;
        packet[offset++] = 0x00;
        packet[offset++] = 0x00;
        packet[offset++] = 0x80;
        packet[offset++] = pts >= 0 ? (byte)0x80 : (byte)0x00;
        packet[offset++] = pts >= 0 ? (byte)5 : (byte)0;
        if (pts >= 0)
        {
            packet[offset++] = (byte)(0x21 | ((pts >> 29) & 0x0E));
            packet[offset++] = (byte)((pts >> 22) & 0xFF);
            packet[offset++] = (byte)(((pts >> 14) & 0xFE) | 0x01);
            packet[offset++] = (byte)((pts >> 7) & 0xFF);
            packet[offset] = (byte)(((pts << 1) & 0xFE) | 0x01);
        }

        return packet;
    }

    private static byte[] Section(byte tableId, byte[] body)
    {
        var sectionLength = body.Length + 4;
        var section = new byte[3 + sectionLength];
        section[0] = tableId;
        section[1] = (byte)(0xB0 | ((sectionLength >> 8) & 0x0F));
        section[2] = (byte)sectionLength;
        body.CopyTo(section, 3);
        return section;
    }

    private static byte[] Program()
    {
        return
        [
            0x00, 0x01,
            0xC1,
            0x00,
            0x00,
            0x00, 0x01,
            0xE1, 0x00,
            0, 0, 0, 0,
        ];
    }

    private static byte[] Map()
    {
        return
        [
            0x00, 0x01,
            0xC1,
            0x00,
            0x00,
            0xE1, 0x00,
            0xF0, 0x00,
            0x1B,
            0xE1, 0x00,
            0xF0, 0x00,
            0, 0, 0, 0,
        ];
    }
}

internal static class SnapshotAssertions
{
    public static byte[] Bytes(this ClipSnapshot snapshot)
    {
        using var stream = new MemoryStream();
        snapshot.WriteTo(stream);
        Assert.Equal(snapshot.Length, stream.Length);
        return stream.ToArray();
    }
}

public class UpdateTests
{
    [Fact]
    public void SnoozeSurvivesRestartAndChecksButOnlyForTheSameVersion()
    {
        var now = DateTime.UtcNow;
        ReleaseInfo Release(string version) => new()
        {
            Version = version,
            Notes = "Short summary.\n\nDetails.",
            AssetUrl = $"https://github.com/{UpdateSource.Owner}/{UpdateSource.Repo}/releases/download/v{version}/{UpdateSource.AssetName}"
        };
        var settings = new AppSettings { Reminder = UpdateReminder.FromRelease(Release("1.1"), "1.0", null)!.Snooze(now) };
        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        var saved = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!.Reminder;
        var notified = saved! with { Notified = true };
        Assert.True(UpdateReminder.FromRelease(Release("1.1"), "1.0", notified)!.Notified);
        Assert.False(UpdateReminder.FromRelease(Release("1.2"), "1.0", notified)!.Notified);
        Assert.False(notified.Snooze(now).Notified);
        var same = UpdateReminder.FromRelease(Release("1.1"), "1.0", saved)!;
        Assert.Equal("Short summary.", same.Summary);
        Assert.False(same.Visible("1.0", "", now.AddHours(24).AddSeconds(-1)));
        Assert.True(same.Visible("1.0", "", now.AddHours(24)));
        Assert.False(same.Visible("1.1", "", now.AddDays(2)));
        Assert.True(UpdateReminder.FromRelease(Release("1.2"), "1.0", saved)!.Visible("1.0", "", now));
        Assert.Null(UpdateReminder.FromRelease(Release("1.0"), "1.0", saved));
        Assert.Null(UpdateReminder.FromRelease(new ReleaseInfo { Version = "1.2" }, "1.0", saved));
    }

    [Fact]
    public void NewerReleasePromptsUntilItIsSkipped()
    {
        Assert.True(UpdateCheck.IsNewer("0.1.0", "0.2.0"));
        Assert.False(UpdateCheck.IsNewer("0.2.0", "0.2.0"));
        Assert.False(UpdateCheck.IsNewer("0.3.0", "0.2.0"));
        Assert.True(UpdateCheck.ShouldPrompt("0.1.0", "0.2.0", ignored: "0.2.0", manual: true));
        Assert.False(UpdateCheck.ShouldPrompt("0.1.0", "0.2.0", ignored: "0.2.0", manual: false));
        Assert.True(UpdateCheck.Due(null, DateTime.UtcNow));
        Assert.False(UpdateCheck.Due(DateTime.UtcNow.ToString("o"), DateTime.UtcNow));
    }

    [Fact]
    public void ReleaseJsonKeepsTheWindowsZipAndRejectsOtherHosts()
    {
        var info = UpdateCheck.Parse("""
            {
              "tag_name": "v0.2.0",
              "body": "Buffer fix.",
              "html_url": "https://github.com/5055rips/rip-clip-and-ship/releases/tag/v0.2.0",
              "assets": [
                {
                  "name": "RipClipShip-win-x64.zip",
                  "browser_download_url": "https://github.com/5055rips/rip-clip-and-ship/releases/download/v0.2.0/RipClipShip-win-x64.zip",
                  "digest": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                }
              ]
            }
            """);
        Assert.NotNull(info);
        Assert.Equal("0.2.0", info.Version);
        Assert.Equal("Buffer fix.", info.Notes);
        var withCheck = UpdateCheck.Parse("""
            {
              "tag_name": "v0.2.0",
              "body": "Buffer fix.\n\n<!-- verify -->\n## Verify\n\nSHA-256 of `RipClipShip-win-x64.zip`: `aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa`\n\nVirusTotal: https://www.virustotal.com/gui/file/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n<!-- /verify -->\n",
              "assets": []
            }
            """);
        Assert.NotNull(withCheck);
        Assert.Equal("Buffer fix.", withCheck.Notes);
        Assert.DoesNotContain("verify", withCheck.Notes, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("virustotal", withCheck.Notes, StringComparison.OrdinalIgnoreCase);
        Assert.True(UpdateCheck.IsReleaseAsset(info.AssetUrl));
        Assert.Equal(64, info.Sha256.Length);
        Assert.False(UpdateCheck.IsReleaseAsset("https://example.com/RipClipShip-win-x64.zip"));
        Assert.False(UpdateCheck.IsReleaseAsset("http://github.com/5055rips/rip-clip-and-ship/releases/download/v0.2.0/RipClipShip-win-x64.zip"));
    }

    [Fact]
    public void UpdateCopiesTheStagedTreeWithoutPurgingTheInstallFolder()
    {
        var script = UpdateClient.ApplyScript(123, "stage", @"C:\My Apps", @"C:\My Apps\RipClipShip.exe");
        Assert.Contains("robocopy \"stage\" \"C:\\My Apps\" /E", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/MIR", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/PURGE", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("%TEMP%", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("if errorlevel 8", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"""C:\My Apps\RipClipShip.exe""", script);
    }

    [Theory]
    [InlineData("")]
    [InlineData("release/")]
    public void UpdateStagesOnlyTheAppAndBundledFfmpeg(string prefix)
    {
        var root = Directory.CreateTempSubdirectory("ripclipship-release-");
        try
        {
            var zip = Path.Combine(root.FullName, "release.zip");
            string[] files = ["RipClipShip.exe", "ffmpeg/ffmpeg.exe", "ffmpeg/ffprobe.exe",
                "ffmpeg/ffplay.exe", "ffmpeg/avcodec-62.dll", "ffmpeg/FFMPEG-LICENSE.txt"];
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (var name in files)
                    archive.CreateEntry(prefix + name);
                archive.CreateEntry(prefix + "settings.json");
                archive.CreateEntry(prefix + "de/user.dll");
                archive.CreateEntry(prefix + "ffmpeg/notes.txt");
                archive.CreateEntry(prefix + "ffmpeg/other/unrelated.dll");
            }

            var stage = UpdateCheck.ExtractChecked(zip, Path.Combine(root.FullName, "stage"));
            Assert.All(files, name => Assert.True(File.Exists(Path.Combine(stage, name))));
            Assert.Equal(files.Length, Directory.GetFiles(stage, "*", SearchOption.AllDirectories).Length);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void UpdateNeverClearsOrOverwritesAnExistingStagingFolder()
    {
        var root = Directory.CreateTempSubdirectory("ripclipship-existing-");
        try
        {
            var zip = Path.Combine(root.FullName, "release.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                archive.CreateEntry("RipClipShip.exe");
            var stage = root.CreateSubdirectory("stage");
            var existing = Path.Combine(stage.FullName, "RipClipShip.exe");
            var unrelated = Path.Combine(stage.CreateSubdirectory("runtimes").FullName, "keep.json");
            File.WriteAllText(existing, "old");
            File.WriteAllText(unrelated, "keep");

            Assert.Throws<InvalidOperationException>(() => UpdateCheck.ExtractChecked(zip, stage.FullName));
            Assert.Equal("old", File.ReadAllText(existing));
            Assert.Equal("keep", File.ReadAllText(unrelated));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ZipOutsideTheFolderIsRejected()
    {
        var root = Path.Combine(Path.GetTempPath(), "ripclipship-zip-" + Guid.NewGuid().ToString("N"));
        var zip = root + ".zip";
        Directory.CreateDirectory(root);
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("../RipClipShip.exe");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("nope");
            }

            Assert.Throws<InvalidOperationException>(() => UpdateCheck.ExtractChecked(zip, root + "-out"));
        }
        finally
        {
            if (File.Exists(zip))
                File.Delete(zip);
            if (Directory.Exists(root))
                Directory.Delete(root, true);
            if (Directory.Exists(root + "-out"))
                Directory.Delete(root + "-out", true);
        }
    }
}

public class FfmpegFetchTests
{
    [Fact]
    public void ExtractKeepsTheBinFolderAndRejectsAParentPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "ripclipship-ffmpeg-" + Guid.NewGuid().ToString("N"));
        var zip = root + ".zip";
        var dest = root + "-out";
        Directory.CreateDirectory(root);
        try
        {
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                var exe = archive.CreateEntry("build/bin/ffmpeg.exe");
                using (var writer = new StreamWriter(exe.Open()))
                    writer.Write("exe");
                var dll = archive.CreateEntry("build/bin/avcodec.dll");
                using (var writer = new StreamWriter(dll.Open()))
                    writer.Write("dll");
                archive.CreateEntry("build/doc/readme.txt");
            }

            FfmpegFetch.Extract(zip, dest);
            Assert.True(File.Exists(Path.Combine(dest, "ffmpeg.exe")));
            Assert.True(File.Exists(Path.Combine(dest, "avcodec.dll")));
            Assert.False(File.Exists(Path.Combine(dest, "readme.txt")));

            var bad = root + "-bad.zip";
            using (var archive = ZipFile.Open(bad, ZipArchiveMode.Create))
                archive.CreateEntry("../ffmpeg.exe");
            Assert.Throws<InvalidOperationException>(() => FfmpegFetch.Extract(bad, dest + "-bad"));
        }
        finally
        {
            if (File.Exists(zip))
                File.Delete(zip);
            if (Directory.Exists(root))
                Directory.Delete(root, true);
            if (Directory.Exists(dest))
                Directory.Delete(dest, true);
            if (File.Exists(root + "-bad.zip"))
                File.Delete(root + "-bad.zip");
            if (Directory.Exists(dest + "-bad"))
                Directory.Delete(dest + "-bad", true);
        }
    }
}

public class InstalledGameTests
{
    [Fact]
    public void SteamLibraryPathAndPresentExeAreKept()
    {
        var vdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"		"D:\\Steam"
                }
            }
            """;
        Assert.Contains(@"D:\Steam", InstalledGames.SteamLibraries(vdf));

        var root = Path.Combine(Path.GetTempPath(), "ripclipship-games-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "Path of Exile 2");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "PathOfExile_x64.exe"), [1]);
        File.WriteAllBytes(Path.Combine(folder, "PackCheck.exe"), [1]);
        Directory.CreateDirectory(Path.Combine(folder, "logs"));
        File.WriteAllText(Path.Combine(folder, "logs", "Client.txt"), "");
        try
        {
            var games = InstalledGames.Find([root], []);
            var poe2 = Assert.Single(games, game => game.Title == "Path of Exile 2");
            Assert.True(poe2.Installed);
            Assert.Equal(["PathOfExile_x64.exe"], poe2.Processes);
            Assert.EndsWith(Path.Combine("logs", "Client.txt"), poe2.ClientLog);
            var poe1 = Assert.Single(games, game => game.Title == "Path of Exile");
            Assert.False(poe1.Installed);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SteamCopyOnAnotherDriveIsKeptBesideStandalone()
    {
        var root = Path.Combine(Path.GetTempPath(), "ripclipship-games-" + Guid.NewGuid().ToString("N"));
        var standalone = Path.Combine(root, "ggg", "Path of Exile");
        var steam = Path.Combine(root, "D", "steamapps", "common", "Path of Exile");
        Directory.CreateDirectory(standalone);
        Directory.CreateDirectory(Path.Combine(steam, "logs"));
        File.WriteAllBytes(Path.Combine(standalone, "PathOfExile_x64.exe"), [1]);
        File.WriteAllBytes(Path.Combine(steam, "PathOfExile_x64Steam.exe"), [1]);
        File.WriteAllBytes(Path.Combine(steam, "Client.exe"), [1]);
        File.WriteAllText(Path.Combine(steam, "logs", "Client.txt"), "");
        try
        {
            var games = InstalledGames.FindAll([Path.Combine(root, "ggg")], [Path.Combine(root, "D")]);
            var installed = games.Where(game => game.Title == "Path of Exile" && game.Installed).ToList();
            Assert.Equal(2, installed.Count);
            Assert.Contains(installed, game => game.Store == "" && game.Processes.SequenceEqual(["PathOfExile_x64.exe"]));
            Assert.Contains(installed, game => game.Store == "Steam" && game.InstallFolder == steam && game.Processes.SequenceEqual(["PathOfExile_x64Steam.exe"]));

            var settings = new AppSettings
            {
                WatchedProcesses = ["PathOfExile_x64.exe", "Client.exe"],
                ClientLogs = [],
            };
            Assert.True(InstalledGames.Adopt(settings, installed));
            Assert.DoesNotContain("Client.exe", settings.WatchedProcesses);
            Assert.Contains("PathOfExile_x64Steam.exe", settings.WatchedProcesses);
            Assert.Contains(Path.Combine(steam, "logs", "Client.txt"), settings.ClientLogs);
            Assert.Equal(2, settings.KnownInstalls.Count);
            Assert.False(InstalledGames.Adopt(settings, installed));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

public class ClipFileTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeleteOnlyRemovesTheConfirmedMaster(bool masterExists)
    {
        var root = Directory.CreateTempSubdirectory("ripclipship-clips-");
        try
        {
            var stem = Path.Combine(root.FullName, "2026-12-18 10-24-00-123");
            var master = stem + ".mp4";
            if (masterExists)
                File.WriteAllText(master, "master");
            string[] others = [stem + ".jpg", stem + ".ts", stem + "-discord.mp4", Path.Combine(root.FullName, "other.mp4")];
            foreach (var path in others)
                File.WriteAllText(path, "keep");

            ClipFiles.Delete(master);
            Assert.False(File.Exists(master));
            Assert.All(others, path => Assert.Equal("keep", File.ReadAllText(path)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

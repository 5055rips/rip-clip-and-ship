using System.IO;
using System.IO.Compression;
using Xunit;
using RipClipShip.Capture;
using RipClipShip.Death;
using RipClipShip.Export;
using RipClipShip.Hotkey;

namespace RipClipShip.Tests;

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
        Assert.Contains("1440p tall", picture);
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
        Assert.Contains("rawvideo", args);
        Assert.Contains("nv12", args);
        Assert.Contains("cfr", args);
        Assert.Contains("0:v:0", args);
        Assert.DoesNotContain("-use_wallclock_as_timestamps", args);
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
        Assert.Contains("p6", share);
        Assert.Contains("vbr", share);
        Assert.Contains("qres", share);
        var fit = CaptureArguments.Fit("in.mp4", "out.mp4", EncoderKind.Qsv, 2_000_000, codec: "AV1");
        Assert.Contains(fit, arg => arg.Contains("av1_qsv", StringComparison.Ordinal));
        var preview = CaptureArguments.Preview("in.mp4", "out.mp4", EncoderKind.Nvenc, hardwareDecode: true);
        Assert.Contains("av1_cuvid", preview);
        Assert.Contains("h264_nvenc", preview);
        Assert.DoesNotContain(preview, arg => arg.Contains("720", StringComparison.Ordinal));
        Assert.Contains("16000k", CaptureArguments.Preview("in.mp4", "out.mp4", EncoderKind.Nvenc, true, 16000));
        Assert.Contains("scale=in_range=tv:out_range=pc", preview);
        Assert.Contains(preview, arg => arg.Contains("video_full_range_flag=1", StringComparison.Ordinal));
        Assert.InRange(Bitrate.PreviewKbps(3440, 1440), 20000, 28000);
        Assert.DoesNotContain("av1_nvenc", preview);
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

    [Fact]
    public void SavedClipKeepsNamedAudioTracks()
    {
        var ffmpeg = @"C:\Users\gormu\AppData\Local\Temp\ripclipship-ffmpeg\ffmpeg-n8.1.4-42-g989534991c-win64-lgpl-shared-8.1\bin\ffmpeg.exe";
        if (!File.Exists(ffmpeg))
            return;
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        var folder = Path.Combine(Path.GetTempPath(), "rip-named-tracks");
        Directory.CreateDirectory(folder);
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
    }

    [Fact]
    public void Av1BrandMarksAPreviewCandidate()
    {
        var path = Path.Combine(Path.GetTempPath(), "ripclipship-av1-brand.mp4");
        File.WriteAllBytes(path, "xxxxftypisomav01iso2mp41"u8.ToArray());
        Assert.True(PreviewFile.IsAv1(path));
        File.WriteAllBytes(path, "xxxxftypisomiso2avc1mp41"u8.ToArray());
        Assert.False(PreviewFile.IsAv1(path));
        File.Delete(path);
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

        var snap = ring.Snapshot();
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

        Assert.Equal(3, Count(ring.Snapshot(), "moof"));
        Assert.InRange(ring.DurationSeconds, 1.9, 2.05);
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
        Assert.Equal(1, Count(ring.Snapshot(), "moof"));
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

        var snap = ring.Snapshot();
        Assert.True(snap.Length >= TsRing.PacketSize);
        Assert.Equal(0, snap.Length % TsRing.PacketSize);
        Assert.Equal(0x47, snap[0]);
        Assert.Equal(0, TsRing.Pid(snap));
        Assert.InRange(ring.DurationSeconds, 1, 2.05);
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

public class UpdateTests
{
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
    [Fact]
    public void DeleteRemovesTheVideoAndTheFilesSavedWithIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "ripclipship-clips-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var master = Path.Combine(root, "2026-12-18 10-24-00-123.mp4");
        foreach (var path in ClipFiles.Siblings(master))
            File.WriteAllBytes(path, [1, 2, 3]);
        var other = Path.Combine(root, "other.mp4");
        File.WriteAllBytes(other, [4]);
        try
        {
            ClipFiles.Delete(master);
            Assert.All(ClipFiles.Siblings(master), path => Assert.False(File.Exists(path)));
            Assert.True(File.Exists(other));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

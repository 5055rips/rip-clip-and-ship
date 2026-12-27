using System.IO;
using RipClipShip.Capture;
using RipClipShip.Export;
using Xunit;

namespace RipClipShip.Tests;

public class DiscordPreparationTests
{
    [Fact]
    public void SharingOriginalRequiresKnownUnmodifiedStreams()
    {
        var info = new ClipMetadata(20, "av1", [new(0, "Game")], 1920, 1080, PlainMp4: true);
        Assert.True(DiscordRequest.Unchanged(info, "AV1", [0]));
        Assert.False(DiscordRequest.Unchanged(info, "AV1", []));
        Assert.False(DiscordRequest.Unchanged(info, "AV1", null));
        Assert.False(DiscordRequest.Unchanged(info, "H.264", [0]));
        Assert.False(DiscordRequest.Unchanged(info with { PlainMp4 = false }, "AV1", [0]));
        Assert.False(DiscordRequest.Unchanged(info with { Tracks = [new(0, "Game"), new(1, "Mic")] }, "AV1", [0]));
        Assert.True(DiscordRequest.Unchanged(info with { Tracks = [] }, "AV1", []));
    }

    [Fact]
    public async Task OriginalBypassesEncoderButChangedFilesNeverReuse()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(folder.FullName, "clip.mp4");
            File.WriteAllText(source, "test");
            var request = new DiscordRequest(source, FileStamp.Read(source), 10, 0, 10, "AV1", 100, 4, "0", true);
            Assert.False((request with { Cap = 2 }).Direct);
            Assert.False((request with { End = 9 }).Direct);
            Assert.False((request with { Start = .001 }).Direct);
            Assert.NotEqual(request, request with { Audio = "" });
            using var prep = new DiscordPreparation(request, "missing", EncoderKind.None, folder.FullName);
            Assert.Equal(source, await prep.Publish());
            Assert.Single(folder.GetFiles());
            File.AppendAllText(source, "second");
            await Assert.ThrowsAsync<IOException>(() => prep.Publish());
        }
        finally { folder.Delete(true); }
    }

    [NvencFact]
    public async Task PreciseTrimKeepsPictureAndToneWithinOneFrame()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var ff = NvencFactAttribute.Ffmpeg;
            var source = Path.Combine(folder.FullName, "sync.mp4");
            FfmpegRun.Run(ff, ["-v", "error", "-f", "lavfi", "-i",
                "color=black:s=320x180:r=30:d=2[dark];color=white:s=320x180:r=30:d=2[light];[dark][light]concat=n=2:v=1:a=0",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2,adelay=2000:all=1",
                "-r", "30", "-c:v", "h264_nvenc", "-bf", "0", "-g", "30", "-c:a", "aac", source]);
            var stamp = FileStamp.Read(source);
            var request = new DiscordRequest(source, stamp, 4, 1.1, 3.1, "H.264", 20_000_000, stamp.Bytes/2, "0", false);
            using var prep = new DiscordPreparation(request, ff, EncoderKind.Nvenc, folder.FullName);
            var cut = await prep.Publish();
            var report = AudioTracks.RunProbe(ff, ["-hide_banner", "-i", cut, "-vf", "blackdetect=d=0.2",
                "-af", "silencedetect=n=-40dB:d=0.2", "-f", "null", "-"], true);
            double At(string name)
            {
                var match = System.Text.RegularExpressions.Regex.Match(report, name + @":\s*([0-9.]+)");
                Assert.True(match.Success, report);
                return double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            var video = At("black_end");
            var audio = At("silence_end");
            Assert.InRange(Math.Abs(video - .9), 0, 1d/30);
            Assert.InRange(Math.Abs(video - audio), 0, 1d/30);
        }
        finally { folder.Delete(true); }
    }

    [NvencFact]
    public async Task CleanCutCopiesOnlySelectedFramesAndReusesPublishedFile()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var ff = NvencFactAttribute.Ffmpeg;
            var probe = FfmpegLocator.ProbeBeside(ff)!;
            var source = Path.Combine(folder.FullName, "clip.mp4");
            FfmpegRun.Run(ff, ["-v","error","-f","lavfi","-i","testsrc2=size=320x180:rate=30:d=4",
                "-f","lavfi","-i","sine=frequency=440:duration=4","-f","lavfi","-i","anullsrc=d=4",
                "-map","0:v","-map","1:a","-map","2:a","-c:v","h264_nvenc","-bf","0","-g","30","-c:a","aac",source]);
            var stamp = FileStamp.Read(source);
            Assert.False(AudioTracks.Inspect(ff, probe, source).PlainMp4);
            var request = new DiscordRequest(source, stamp, 4, 1, 3, "H.264", 20_000_000, stamp.Bytes/2, "", false);
            var discarded = new DiscordPreparation(request with { Audio = "0" }, ff, EncoderKind.Nvenc, folder.FullName);
            await discarded.Prepare();
            discarded.Dispose();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discarded.Publish());
            Assert.True(SpinWait.SpinUntil(() => folder.GetFiles("*.part").Length == 0, 3000));
            using var prep = new DiscordPreparation(request, ff, EncoderKind.Nvenc, folder.FullName);
            await prep.Prepare();
            Assert.Empty(folder.GetFiles("*-discord.mp4"));
            var result = await prep.Publish();
            Assert.Equal(result, await prep.Publish());
            Assert.Single(folder.GetFiles("*-discord.mp4"));
            var info = AudioTracks.Inspect(ff, probe, result);
            Assert.Empty(info.Tracks!);
            Assert.InRange(info.Duration, 1.999, 2.001);
            string[] Hashes(string path) => AudioTracks.RunProbe(probe, ["-v","error","-select_streams","v:0",
                "-show_entries","packet=data_hash","-show_data_hash","sha256","-of","csv=p=0",path])
                .Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(Hashes(source)[30..90], Hashes(result));
            Assert.False(DiscordTrim.TryCopy(ff, source, Path.Combine(folder.FullName, "unused"), EncoderKind.None,
                [], 1.125, 3, request.Cap, default));
            using var precise = new DiscordPreparation(request with { Start = 1.125, Audio = "1" }, ff, EncoderKind.Nvenc, folder.FullName);
            var cut = await precise.Publish();
            var preciseInfo = AudioTracks.Inspect(ff, probe, cut);
            Assert.InRange(preciseInfo.Duration, 1.83, 1.93);
            Assert.Single(preciseInfo.Tracks!);
            // Only the silent second track was requested. Check for leakage from the sine wave.
            var audio = AudioTracks.RunProbe(ff, ["-v","info","-i",cut,"-vn","-af","volumedetect","-f","null","-"], true);
            Assert.Contains("max_volume: -91", audio);
            File.AppendAllText(result, "changed");
            Assert.False(prep.Reusable);
        }
        finally { folder.Delete(true); }
    }
}

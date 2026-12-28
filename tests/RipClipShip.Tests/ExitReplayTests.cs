using RipClipShip.Capture;
using RipClipShip.Export;
using System.IO;
using System.Text.Json;
using Xunit;

namespace RipClipShip.Tests;

public class ExitReplayTests
{
    [Fact]
    public void PriorSettingsKeepBufferAndReceiveThirtySeconds()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{\"BufferSeconds\":75}")!;
        SettingsStore.Normalize(settings);
        Assert.Equal(75, settings.BufferSeconds);
        Assert.Equal(30, settings.ReplayGraceSeconds);
        Assert.Equal(new[] { 0, 15, 30, 60, 75 }, ExitReplay.Options(75));
        settings.ReplayGraceSeconds = 120;
        SettingsStore.Normalize(settings);
        Assert.Equal(75, settings.ReplayGraceSeconds);
        settings.ReplayGraceSeconds = 0;
        SettingsStore.Normalize(settings);
        Assert.Equal(0, settings.ReplayGraceSeconds);
    }

    [Fact]
    public void ExactBoundaryAndReplacementPreventLateSaves()
    {
        using var disabled = new ExitReplay(500, 0, "Game", []);
        Assert.False(disabled.BeginSave(500));
        foreach (IClipBuffer ring in new IClipBuffer[] { new TsRing(30, 1024), new Mp4Ring(30, 1024) })
        {
            using var replay = new ExitReplay(500, 30, "Game", ["Game", "Mic"], ring);
            Assert.Same(ring, replay.Ring);
            Assert.True(replay.BeginSave(30499));
            Assert.False(replay.BeginSave(30499));
            replay.EndSave();
            Assert.False(replay.BeginSave(30500));
            replay.Dispose();
            Assert.False(replay.Available(600));
        }
    }

    [Fact]
    public async Task ObsCleanupWaitsForPendingWriteAndActiveSave()
    {
        var path = Path.GetTempFileName();
        try
        {
            var pending = new TaskCompletionSource<string>();
            using var replay = new ExitReplay(0, 15, "Game", [], file: pending.Task);
            Assert.True(replay.BeginSave(1));
            replay.Dispose();
            pending.SetResult(path);
            Assert.True(File.Exists(await replay.FileTask!));
            replay.EndSave();
            Assert.False(File.Exists(path));
        }
        finally { File.Delete(path); }
    }

    [NvencFact]
    public void RetainedReplayRemuxesAfterRecorderDetaches()
    {
        var ff = NvencFactAttribute.Ffmpeg;
        var dir = Directory.CreateTempSubdirectory("rcs-grace-");
        try
        {
            foreach (var mp4 in new[] { false, true })
            {
                var source = Path.Combine(dir.FullName, mp4 ? "av1.mp4" : "h264.ts");
                var output = source + ".saved.mp4";
                string[] container = mp4
                    ? ["-movflags", "frag_every_frame+empty_moov+default_base_moof"] : ["-f", "mpegts"];
                FfmpegRun.Run(ff, ["-v", "error", "-nostdin", "-f", "lavfi", "-i",
                    "testsrc2=s=640x360:r=30:d=4", "-c:v", mp4 ? "libsvtav1" : "h264_nvenc",
                    "-preset", mp4 ? "12" : "p1", "-g", "30", .. container, source]);
                IClipBuffer ring = mp4 ? new Mp4Ring(30, 16000000) : new TsRing(30, 16000000);
                ring.Append(File.ReadAllBytes(source));
                using var grace = new ExitReplay(0, 30, "Game", [], ring);
                File.Delete(source);
                Assert.True(grace.BeginSave(29999));
                var snapshot = grace.Ring!.Snapshot();
                grace.Dispose();
                ClipExport.Remux(ff, snapshot, output, mp4, grace.Titles);
                grace.EndSave();
                var info = AudioTracks.Inspect(ff, FfmpegLocator.ProbeBeside(ff), output);
                Assert.InRange(info.Duration, 3.5, 4.5);
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void FailedObsReplayIsUnavailable()
    {
        using var replay = new ExitReplay(0, 30, "Game", [],
            file: Task.FromException<string>(new IOException()));
        Assert.False(replay.BeginSave(1));
    }
}

using System.IO;
using RipClipShip.Capture;
using RipClipShip.Export;
using System.Text.Json;
using Xunit;

namespace RipClipShip.Tests;

public class RecordingHealthTests
{
    [Fact]
    public void EvictionsFollowClipWindowAndStageTimingsSurviveSaving()
    {
        var health = new FrameHealth(120, 30, 3440, 1440, EncoderKind.Nvenc, true);
        health.Record(0, true, 0, 14, true);
        health.Record(1_500_000, true, 0, 15, true);
        health.Pipeline.Pipe.Add(2, 8);
        health.Pipeline.Pipe.Add(30, 8);
        var stats = health.Read(2, 1, 0);
        Assert.Equal(1, stats.Dropped);
        Assert.Contains("Raw FFmpeg pipe: 16.00/30.00 ms | over budget: 1/2", stats.ToString());
        Assert.Equal(stats, JsonSerializer.Deserialize<CaptureStats>(JsonSerializer.Serialize(stats)));
    }

    [Fact]
    public void SavedReplayCountsOnlyItsOwnFramesAndGaps()
    {
        var timing = new FrameHealth(60, 300, 3440, 1440, EncoderKind.Nvenc, true);
        timing.Record(100, false, 900);
        timing.Record(1_000_000, true, 0);
        timing.Record(1_016_667, false, 7);
        timing.Record(1_300_000, true, 0);
        timing.Record(2_000_000, true, 13);
        timing.Record(2_100_000, false, 800);
        var snapshot = new ClipSnapshot { DurationSeconds = 1, LatestSeconds = 2, VideoFrames = 4 };
        var saved = SavedHealth.Window(timing, snapshot, 2.5, .75, 83);
        Assert.Equal(4, saved.Capture!.Frames);
        Assert.Equal(3, saved.Capture.Fresh);
        Assert.Equal(2, saved.Capture.Gaps);
        Assert.Equal(700, saved.Capture.MaxGapMs);
        Assert.Equal(13, saved.Capture.MaxQueueMs);
        Assert.Equal(750, saved.Capture.LagMs);
        Assert.Equal(500, saved.MissingTailMs);
        Assert.Equal(saved, JsonSerializer.Deserialize<SavedHealth>(JsonSerializer.Serialize(saved)));
    }

    [Fact]
    public void LiveRollingWindowHandlesWrapAndOngoingStall()
    {
        var health = new FrameHealth(30, 30, 1920, 1080, EncoderKind.Amf, false);
        for (int i = 0; i <= 3000; i++) health.Record(i * 1_000_000L / 30, true, 0);
        var live = health.Read(101, 10, 1);
        Assert.Equal(271, live.Fresh);
        Assert.Equal(1000, live.MaxGapMs);
        Assert.Equal(1, live.Gaps);
        Assert.DoesNotContain("NaN", health.Read(0, 0, 0).ToString());
    }

    [Fact]
    public void ClipIndexTracksOnlyCompleteFramesThroughTheCut()
    {
        var replay = new ReplayBuffer(30, 50000);
        for (int i = 0; i < 8; i++)
        {
            replay.BeginVideo(i, i % 3 == 0);
            replay.Write([10]);
            if (i < 7) replay.CompleteVideo();
        }
        Assert.Equal(5, replay.Snapshot(4).VideoFrames);
        Assert.Equal(7, replay.Snapshot(10).VideoFrames);
    }

    [Fact]
    public void ReportsSignedAudioOffsetsWithoutStreamNamesOrPaths()
    {
        var report = MediaHealth.Parse("""
            {"streams":[{"codec_type":"video","codec_name":"av1","width":1280,"height":536,"avg_frame_rate":"30/1","start_time":"0.600","duration":"19.03"},
            {"codec_type":"audio","start_time":"0","duration":"19.628","tags":{"title":"private-name"}},
            {"codec_type":"audio","start_time":"0.6","duration":"19.43"}],"filename":"private-path"}
            """)!;
        Assert.Equal(-.6, report.AudioStart!.Value, 4);
        Assert.Equal(.4, report.AudioEnd!.Value, 4);
        Assert.Equal(30d, report.Fps);
        Assert.DoesNotContain("private", report.ToString());
        Assert.Contains("600 ms", report.ToString());
        Assert.Equal(report, JsonSerializer.Deserialize<MediaHealth>(JsonSerializer.Serialize(report)));
    }

    [Fact]
    public void MissingAudioAndUnknownRateAreNotInvented()
    {
        var report = MediaHealth.Parse("""
            {"streams":[{"codec_type":"video","avg_frame_rate":"0/0","codec_name":"private-name"}]}
            """)!;
        Assert.Null(report.Fps);
        Assert.Null(report.AudioStart);
        Assert.DoesNotContain("private", report.ToString());
        Assert.Contains("No audio", report.ToString());
    }

    [Fact]
    public void MotionScanIncludesFreezeAtEndAndIgnoresOtherOutput()
    {
        var summary = MotionScan.Parse(new StringReader("""
            lavfi.freezedetect.freeze_start=0.5
            lavfi.freezedetect.freeze_duration=0.6
            lavfi.freezedetect.freeze_end=1.1
            lavfi.freezedetect.freeze_start=2
            filename=private
            """), 3);
        Assert.Equal(new MotionScan(2, 1.6, 1), summary);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => MotionScan.Analyze("unused", "none", 3, stop.Token));
    }

    [Fact]
    public void SavedDataStaysWithItsClipAndIsReadableAfterReopening()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "private.mp4");
        File.WriteAllText(path, "sample");
        var clip = LibraryClip.Read(path);
        try
        {
            var stats = SavedHealth.Obs();
            var export = new ShareHealth(true, 0, 3, 12, 20, 0, null);
            clip.StoreHealth(".health", stats);
            clip.StoreHealth(".share", export);
            var reopened = LibraryClip.Read(path);
            Assert.Equal(stats, reopened.ReadHealth<SavedHealth>(".health"));
            Assert.Equal(export, reopened.ReadHealth<ShareHealth>(".share"));
            var report = ClipHealth.Describe(reopened, Path.Combine(dir.FullName, "missing.exe"), false, default);
            Assert.Contains("OBS", report);
            Assert.DoesNotContain("private", report);
            File.AppendAllText(path, "changed");
            Assert.Null(LibraryClip.Read(path).ReadHealth<SavedHealth>(".health"));
        }
        finally
        {
            clip.ClearHealth();
            File.Delete(path);
            dir.Delete();
        }
    }
}

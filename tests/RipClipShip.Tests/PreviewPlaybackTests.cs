using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RipClipShip.Capture;
using RipClipShip.Export;
using RipClipShip.Ui;
using Xunit;
using Xunit.Abstractions;

namespace RipClipShip.Tests;

public class PreviewPlaybackTests(ITestOutputHelper output)
{
    [EditorWindowTests.EditorFact]
    public void ScrubbingReusesTheDecoderAndMatchesIndependentSeeks()
    {
        var ff = Environment.GetEnvironmentVariable("RIPCLIPSHIP_EDITOR_FFMPEG") ?? NvencFactAttribute.Ffmpeg;
        if (!File.Exists(Path.Combine(Path.GetDirectoryName(ff)!, "avformat-62.dll"))) return;
        var temp = Directory.CreateTempSubdirectory("rip-scrub-");
        try
        {
            var file = Path.Combine(temp.FullName, "scrub.mp4");
            FfmpegRun.Run(ff, ["-v", "error", "-nostdin", "-f", "lavfi", "-i",
                "testsrc2=s=320x180:r=30:d=4", "-c:v", "mpeg4", "-g", "30", file]);
            var info = AudioTracks.Inspect(ff, FfmpegLocator.ProbeBeside(ff), file);
            using var session = new PreviewSession(ff, file, info, preferHardware: false);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var pixels = new byte[320 * 180 * 4];
            foreach (int frame in new[] { 0, 1, 2, 95, 11, 119, 30, 30 })
            {
                var time = frame / 30d;
                Assert.True(session.Read(time, true, false, pixels, cancel.Token, still: true), session.Failure);
                var reference = new PreviewPlayback(ff, file, info, EncoderKind.None, []);
                reference.Run(time, info.Duration, true, (expected, _) =>
                {
                    long delta = 0;
                    for (int i = 0; i < pixels.Length; i++) delta += Math.Abs(pixels[i] - expected[i]);
                    Assert.True(delta < pixels.Length * .5, $"Frame {frame} mean error {delta / (double)pixels.Length}");
                }, cancel.Token);
            }
            Assert.Equal(1, session.Opens);
        }
        finally { temp.Delete(true); }
    }

    [Theory]
    [InlineData(false, 640, 360)]
    [InlineData(true, 640, 360)]
    public void DetailedStillsAreIndependentOfPlaybackQuality(bool reduced, int width, int height)
    {
        var info = new ClipMetadata(10, "h264", [], 1920, 1080, 60);
        Assert.Equal((width, height), PreviewDecoder.Size(info, true, reduced));
        Assert.Equal((1280, 720), PreviewDecoder.Size(info, true, reduced, detail: true));
        Assert.Equal(reduced ? (960, 540) : (1280, 720), PreviewDecoder.Size(info, false, reduced));
        var args = PreviewDecoder.Video("clip", info, EncoderKind.None, 1, true, reduced, detail: true);
        Assert.Contains(args, arg => arg.StartsWith("scale=1280:720:", StringComparison.Ordinal));
    }

    [EditorWindowTests.EditorFact]
    public void DragAndReleaseReuseTheFrameInBothModes()
    {
        var ff = Environment.GetEnvironmentVariable("RIPCLIPSHIP_EDITOR_FFMPEG") ?? NvencFactAttribute.Ffmpeg;
        if (!File.Exists(Path.Combine(Path.GetDirectoryName(ff)!, "avformat-62.dll"))) return;
        var temp = Directory.CreateTempSubdirectory("rip-detail-");
        try
        {
            var file = Path.Combine(temp.FullName, "detail.mp4");
            FfmpegRun.Run(ff, ["-v", "error", "-nostdin", "-f", "lavfi", "-i",
                "testsrc2=s=960x540:r=30:d=2", "-c:v", "mpeg4", "-g", "30", file]);
            var info = AudioTracks.Inspect(ff, FfmpegLocator.ProbeBeside(ff), file);
            using var session = new PreviewSession(ff, file, info, preferHardware: false);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            foreach (bool reduced in new[] { false, true })
            {
                var (w,h) = PreviewDecoder.Size(info, true, reduced);
                var small = new byte[w*h*4];
                var large = new byte[960*540*4];
                foreach (var time in new[] { 1.215, .401, 13 / 30d })
                {
                    Assert.True(session.Read(time, true, reduced, small, cancel.Token, still: true), session.Failure);
                    Assert.True(session.Read(time, true, reduced, large, cancel.Token, still: true, detail: true), session.Failure);
                    var reference = new PreviewPlayback(ff, file, info, EncoderKind.None, [], reduced, detail: true);
                    reference.Run(time, info.Duration, true, (pixels, _) =>
                    {
                        long delta = 0;
                        for (int i = 0; i < large.Length; i++) delta += Math.Abs(large[i] - pixels[i]);
                        Assert.True(delta < large.Length * .5, $"Time {time} mean error {delta / (double)large.Length}");
                    }, cancel.Token);
                }
            }
            Assert.Equal(1, session.Opens);
            Assert.Equal(3, session.CacheHits);
            var drag = new byte[640 * 360 * 4];
            for (int i = 0; i < 12; i++)
                Assert.True(session.Read(i / 30d, true, false, drag, cancel.Token, still: true));
            Assert.Equal(8 * drag.Length, session.CachedBytes);
            var hits = session.CacheHits;
            Assert.True(session.Read(0, true, false, drag, cancel.Token, still: true));
            Assert.Equal(hits, session.CacheHits);
            session.Dispose();
            Assert.Equal(0, session.CachedBytes);
        }
        finally { temp.Delete(true); }
    }

    [Theory]
    [InlineData(1920,1080,960,540)]
    [InlineData(3440,1440,960,402)]
    [InlineData(320,180,320,180)]
    public void SmallerPreviewUsesMatchingDecoderAndBitmap(int w, int h, int x, int y)
    {
        var info = new ClipMetadata(40, "av1", [], w, h);
        Assert.Equal((x,y), PreviewDecoder.Size(info, reduced: true));
        foreach (var gpu in new[] { EncoderKind.Nvenc, EncoderKind.Amf, EncoderKind.None })
        {
            var args = PreviewDecoder.Video("clip", info, gpu, 0, false, reduced: true);
            Assert.Contains(args, arg => arg.Contains($"scale={x}:{y}:"));
            if (gpu == EncoderKind.Nvenc) Assert.Contains($"{x}x{y}", args);
        }
    }

    [Fact]
    public void DirectVideoSeeksBeforeInputAndCapsBothDimensionsWithoutEncoding()
    {
        var info = new ClipMetadata(300, "av1", [], 3440, 1440);
        Assert.Equal((1280, 536), PreviewDecoder.Size(info));
        Assert.Equal((1280, 720), PreviewDecoder.Size(info with { Width = 2560 }));
        Assert.Equal((320, 180), PreviewDecoder.Size(info with { Width = 320, Height = 180 }));
        var args = PreviewDecoder.Video("master.mp4", info, EncoderKind.Nvenc, 145.75, false);
        Assert.True(args.IndexOf("-ss") < args.IndexOf("-i"));
        Assert.Contains("145.750", args);
        Assert.Contains("av1_cuvid", args);
        Assert.Contains("1280x536", args);
        Assert.Contains(args, s => s.Contains("out_range=pc"));
        Assert.Contains("rawvideo", args);
        Assert.Equal("pipe:1", args[^1]);
        Assert.DoesNotContain(args, s => s.Contains("nvenc"));
        Assert.Contains("d3d11va", PreviewDecoder.Video("in", info, EncoderKind.Amf, 0, false));
        Assert.Equal((640, 268), PreviewDecoder.Size(info, still: true));
        Assert.Equal((640, 268), PreviewDecoder.Size(info, still: true, reduced: true));
        foreach (var gpu in new[] { EncoderKind.Nvenc, EncoderKind.Amf, EncoderKind.Qsv })
        {
            var still = PreviewDecoder.Video("in", info, gpu, 0, true);
            Assert.DoesNotContain("-hwaccel", still);
            Assert.DoesNotContain(still, x => x.Contains("cuvid", StringComparison.Ordinal));
            Assert.Contains(still, x => x.StartsWith("scale=640:268", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void LiveMixPreservesStereoClampsPeaksAndCanMuteEverything()
    {
        short[] input = [20000, -20000, 100, 300, 20000, -20000, 2, -1, 3, 5, 7, 11];
        var result = new short[4];
        PreviewAudio.Mix(input, result, 3, [1]);
        Assert.Equal(new short[] { 100, 300, 3, 5 }, result);
        PreviewAudio.Mix(input, result, 3, [0, 2]);
        Assert.Equal(new short[] { short.MaxValue, short.MinValue, 9, 10 }, result);
        PreviewAudio.Mix(input, result, 3, []);
        Assert.Equal(new short[4], result);
    }

    [NvencFact]
    public void FirstPlayShowsTheScrubbedPictureAndTracksStaySeparate()
    {
        var ffmpeg = NvencFactAttribute.Ffmpeg;
        var temp = Directory.CreateTempSubdirectory("rip-playback-");
        try
        {
            var master = Path.Combine(temp.FullName, "master.mp4");
            FfmpegRun.Run(ffmpeg, [
                "-v", "error", "-nostdin", "-f", "lavfi", "-i", "color=red:s=320x180:r=30:d=3",
                "-f", "lavfi", "-i", "color=blue:s=320x180:r=30:d=3",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=6",
                "-f", "lavfi", "-i", "anullsrc=cl=stereo:d=1",
                "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]",
                "-map", "[v]", "-map", "2:a", "-map", "3:a", "-map", "2:a",
                "-c:v", "h264_nvenc", "-g", "30", "-c:a", "aac", "-ac", "2", master
            ]);
            var info = AudioTracks.Inspect(ffmpeg, FfmpegLocator.ProbeBeside(ffmpeg), master);
            Assert.False(info.IsAv1);
            Assert.Equal("h264", info.VideoCodec);
            Assert.Equal(30, info.FrameRate);
            Assert.True(info.VideoBits > 0);
            Assert.Equal(3, info.Tracks!.Count);
            var fallback = AudioTracks.Inspect(ffmpeg, null, master);
            Assert.Equal((320, 180), PreviewDecoder.Size(fallback));
            Assert.Equal(info.FrameRate, fallback.FrameRate);
            Assert.Equal(info.VideoCodec, fallback.VideoCodec);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var pcm = new byte[4800 * 4 * 3];
            using (var audio = new PreviewDecoder(ffmpeg, PreviewDecoder.Audio(master, 3, 4, 0.2), cancel.Token))
                Assert.Equal(pcm.Length, audio.Read(pcm));
            short[] samples = new short[4800 * 2];
            for (var track = 0; track < 3; track++)
            {
                PreviewAudio.Mix(MemoryMarshal.Cast<byte, short>(pcm), samples, 3, [track]);
                Assert.Equal(track != 1, samples.Any(s => Math.Abs((int)s) > 100));
            }

            // Test both hardware and software without playing sound on the test machine.
            foreach (var gpu in new[] { EncoderKind.Nvenc, EncoderKind.None })
            {
                var playback = new PreviewPlayback(ffmpeg, master, info with { Tracks = [] }, gpu, []);
                playback.Run(0, 6, true, (frame, _) => Assert.True(frame[2] > frame[0]), cancel.Token);
                playback.Run(4, 6, true, (frame, _) => Assert.True(frame[0] > frame[2]), cancel.Token);
                var elapsed = Stopwatch.StartNew();
                var last = 0d;
                playback.Run(4, 4.5, false, (frame, position) =>
                {
                    Assert.True(frame[0] > frame[2]);
                    Assert.InRange(position, 4, 4.5);
                    last = position;
                }, cancel.Token);
                Assert.True(last >= 4.35);
                Assert.True(elapsed.ElapsedMilliseconds >= 490);
            }
            // Repeated, reverse and cancelled seeks must all leave the same decoder usable.
            using (var session = new PreviewSession(ffmpeg, master, info))
            {
                var pixels = new byte[320 * 180 * 4];
                foreach (var time in new[] { 0d, 4, 1, 1.2, 4, 0 })
                {
                    Assert.True(session.Read(time, true, false, pixels, cancel.Token), session.Failure);
                    Assert.Equal(time < 3, pixels[2] > pixels[0]);
                }
                Assert.Throws<OperationCanceledException>(() =>
                    session.Read(1, true, false, pixels, new CancellationToken(true)));
                Assert.True(session.Read(4, true, false, pixels, cancel.Token), session.Failure);
                Assert.Equal(1, session.Opens);
            }
            using (var unavailable = new PreviewSession(Path.Combine(temp.FullName, "ffmpeg.exe"), master, info))
            {
                var fallbackPlay = new PreviewPlayback(ffmpeg, master, info, EncoderKind.Nvenc, [], session: unavailable);
                fallbackPlay.Run(4, 4.15, false, (frame, _) => Assert.True(frame[0] > frame[2]), cancel.Token);
                Assert.NotNull(unavailable.Failure);
            }
            Assert.Single(temp.GetFiles());
        }
        finally { temp.Delete(true); }
    }

    private sealed class LocalClipFactAttribute : FactAttribute
    {
        public LocalClipFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RIPCLIPSHIP_TEST_CLIP")))
                Skip = "Set RIPCLIPSHIP_TEST_CLIP and RIPCLIPSHIP_TEST_FFMPEG to time a local recording with muted audio output.";
        }
    }

    [LocalClipFact]
    public void PersistentDecoderMatchesProcessAtSeekTargets()
    {
        var file = Environment.GetEnvironmentVariable("RIPCLIPSHIP_TEST_CLIP")!;
        var ff = NvencFactAttribute.Ffmpeg;
        var info = AudioTracks.Inspect(ff, FfmpegLocator.ProbeBeside(ff), file);
        using var session = new PreviewSession(ff, file, info);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var reduced in new[] { false, true })
        {
            var (width,height) = PreviewDecoder.Size(info, reduced: reduced);
            var pixels = new byte[width * height * 4];
            foreach (var fraction in new[] { 0.0, 0.7, 0.3 })
            {
                var t = Math.Floor(info.Duration * fraction);
                Assert.True(session.Read(t, true, reduced, pixels, cancel.Token), session.Failure);
                var reference = new PreviewPlayback(ff, file, info, EncoderKind.Nvenc, [], reduced);
                reference.Run(t, t + 0.02, false, (frame, _) =>
                    Assert.True(pixels.AsSpan().SequenceEqual(frame.AsSpan(0, pixels.Length))), cancel.Token);
            }
        }
        Assert.Equal(PreviewDecoder.Size(info) == PreviewDecoder.Size(info, reduced: true) ? 1 : 2, session.Opens);
    }

    [LocalClipFact]
    public void ReducedPreviewDecodesAtTheRequestedSize()
    {
        var file = Environment.GetEnvironmentVariable("RIPCLIPSHIP_TEST_CLIP")!;
        var ff = NvencFactAttribute.Ffmpeg;
        var info = AudioTracks.Inspect(ff, FfmpegLocator.ProbeBeside(ff), file);
        var (w,h) = PreviewDecoder.Size(info, reduced: true);
        var bitmap = new WriteableBitmap(w,h,96,96,PixelFormats.Bgr32,null);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var count = 0;
        new PreviewPlayback(ff,file,info,EncoderKind.Nvenc,[],reduced: true)
            .Run(0,1,false,(frame, position) =>
            {
                bitmap.WritePixels(new Int32Rect(0,0,w,h),frame,w*4,0);
                count++;
            },cancel.Token);
        output.WriteLine($"Reduced preview {w}x{h}, {count} frames");
        Assert.InRange(count,24,30);
    }

    [LocalClipFact]
    public void CheckLocalClipWhenProvided()
    {
        var file = Environment.GetEnvironmentVariable("RIPCLIPSHIP_TEST_CLIP")!;
        var ffmpeg = NvencFactAttribute.Ffmpeg;
        var timer = Stopwatch.StartNew();
        var info = AudioTracks.Inspect(ffmpeg, FfmpegLocator.ProbeBeside(ffmpeg), file);
        var (width, height) = PreviewDecoder.Size(info);
        output.WriteLine($"Probe {timer.ElapsedMilliseconds} ms, {info.Duration:F2}s, AV1={info.IsAv1}, {info.Tracks?.Count} tracks");
        var bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        foreach (var start in new[] { 0, Math.Floor(info.Duration / 2 + 0.5), Math.Floor(info.Duration * .95 + .5) })
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            // Decode real audio and exercise the device clock, with no audible tracks.
            var playback = new PreviewPlayback(ffmpeg, file, info, EncoderKind.Nvenc, []);
            var count = 0;
            var first = 0L;
            timer.Restart();
            Assert.ThrowsAny<OperationCanceledException>(() => playback.Run(start, info.Duration, false, (frame, position) =>
            {
                bitmap.WritePixels(new Int32Rect(0, 0, width, height), frame, width * 4, 0);
                if (count++ == 0)
                    first = timer.ElapsedMilliseconds;
                if (position >= start + 1)
                    cancel.Cancel();
            }, cancel.Token));
            output.WriteLine($"At {start}s: first picture {first} ms, {count} frames, {timer.ElapsedMilliseconds} ms including stop");
            Assert.InRange(first, 1, 3000);
            Assert.InRange(count, 24, 35);
            Assert.InRange(timer.ElapsedMilliseconds - first, 950, 2000);
        }
    }
}

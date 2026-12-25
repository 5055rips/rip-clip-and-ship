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

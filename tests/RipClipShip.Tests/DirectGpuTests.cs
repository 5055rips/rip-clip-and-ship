using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using RipClipShip.Capture;
using Vortice.Direct3D11;
using Vortice.Direct3D;
using Vortice.DXGI;
using Xunit;

namespace RipClipShip.Tests;

public class DirectGpuTests
{
    [Fact]
    public void OnlyUseLocalMemoryWhenThereIsSpaceForTheGame()
    {
        const long GiB = 1L << 30;
        Assert.Equal(0, GpuPlan.Choose(1920, 1080, 60, GiB, GiB, GiB).QueueFrames);
        Assert.Equal(0, GpuPlan.Choose(1920, 1080, 60, GiB, GiB / 2, GiB).QueueFrames);
        Assert.Equal(0, GpuPlan.Choose(5120, 1440, 60, 16 * GiB, 0, GiB).QueueFrames);
        Assert.Equal(30, GpuPlan.Choose(2560, 1072, 60, 16 * GiB, GiB, GiB).QueueFrames);
        Assert.Equal(0, GpuPlan.Choose(1920, 1080, 60, GiB, 0, 8 * GiB).QueueFrames);
        Assert.True(GpuPlan.Choose(1920, 1080, 60, GiB, 0, 2 * GiB).QueueFrames >= 12);
        Assert.Equal(0, GpuPlan.Choose(3840, 2160, 120, GiB, 0, GiB).QueueFrames);
    }

    [Fact]
    public void StreamCopySupportsBothDirectNvencCodecs()
    {
        var settings = new AppSettings { Codec = "H.264" };
        var args = CaptureArguments.Record(settings, EncoderKind.Nvenc, 1920, 1080, "video", "mic", "game", "discord", true, true);
        Assert.Contains("copy", args);
        foreach (string option in new[] { "hwupload", "h264_nvenc", "-b:v", "-fps_mode", "-g", "-bf", "-force_key_frames" })
            Assert.DoesNotContain(option, args);
        Assert.Contains("title=Discord", args);
        Assert.Throws<ArgumentException>(() => CaptureArguments.Record(settings, EncoderKind.Amf, 1920, 1080, "v", null, direct: true));
        settings.Codec = "AV1";
        var av1 = CaptureArguments.Record(settings, EncoderKind.Nvenc, 1920, 1080, "v", null, direct: true);
        Assert.Contains("copy", av1);
        Assert.Contains("mp4", av1);
        Assert.DoesNotContain("av1_nvenc", av1);
    }

    [Fact]
    public async Task StallsDoNotCreateRepeatsOrChangeTimestamps()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var seen = new List<(int, long)>();
        var freed = new ConcurrentBag<int>();
        using var queue = new DirectQueue(12, n => freed.Add((int)n));
        var writer = Task.Run(() => queue.Drain((n, t) =>
        {
            if ((int)n % 997 == 0) Thread.Sleep(2);
            seen.Add(((int)n, t));
        }, stop.Token));
        var expected = new List<(int, long)>();
        for (int i = 1; i <= 108000; i++)
        {
            long pts = (i - 1L) * 1000000 / 60;
            bool repeat = i % 701 == 0;
            expected.Add((repeat ? i - 1 : i, pts));
            queue.Post(repeat ? 0 : i, pts, stop.Token);
        }
        queue.Complete();
        await writer;
        Assert.NotEmpty(seen);
        Assert.Equal(expected[^1], seen[^1]);
        Assert.True(seen.Zip(seen.Skip(1)).All(pair => pair.First.Item2 < pair.Second.Item2));
        foreach (var item in seen) Assert.Equal(expected[(int)((item.Item2 * 60 + 59) / 1000000)], item);
        Assert.Equal(Enumerable.Range(1, 108000).Where(i => i % 701 != 0), freed.Order());
    }

    [Fact]
    public void CancellationAndFailedEncoderReturnEveryFrameOnce()
    {
        var released = new List<int>();
        using (var q = new DirectQueue(2, n => released.Add((int)n)))
        {
            q.Post(1, 0, default);
            q.Post(2, 100, default);
            Assert.ThrowsAny<OperationCanceledException>(() => q.Post(3, 200, new CancellationToken(true)));
            Assert.Throws<IOException>(() => q.Drain((_, _) => throw new IOException(), default));
        }
        Assert.Equal(new[] { 1, 2, 3 }, released.Order());
    }

    [NvencFact]
    public async Task OffscreenNvencSavesThreeAudioTracksAcrossEncoderRestarts()
    {
        var exe = NvencFactAttribute.Ffmpeg;
        var root = Directory.CreateTempSubdirectory("direct-check-");
        try
        {
            foreach (int fps in new[] { 30, 60, 120 })
                await Compare(root.FullName, exe, fps);
        }
        finally { root.Delete(true); }
    }

    [NvencFact]
    public async Task DirectAv1SavesThreeTracksAndDecodes()
    {
        var root = Directory.CreateTempSubdirectory("av1-check-");
        try
        {
            foreach (int fps in new[] { 30, 60, 120 })
                await Compare(root.FullName, NvencFactAttribute.Ffmpeg, fps, true);
        }
        finally { root.Delete(true); }
    }

    [NvencFact]
    public async Task DirectAv1Ultrawide120()
    {
        var root = Directory.CreateTempSubdirectory("av1-wide-");
        try { await Compare(root.FullName, NvencFactAttribute.Ffmpeg, 120, true, true); }
        finally { root.Delete(true); }
    }

    private static async Task Compare(string folder, string exe, int fps, bool av1 = false, bool wide = false)
    {
        int w = wide ? 3440 : 640, h = wide ? 1440 : 360;
        int frames = fps * 3;
        var settings = new AppSettings { Codec = av1 ? "AV1" : "H.264", FrameRate = fps, Quality = "High" };
        string FileAt(string name) => Path.Combine(folder, name);
        var silence = FileAt("silence.pcm");
        File.WriteAllBytes(silence, new byte[3 * 48000 * 4]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.VideoSupport, levels, out var device, out var context).CheckError();
        using (device)
        using (context)
        using (var mt = device.QueryInterface<ID3D11Multithread>())
        {
            mt.SetMultithreadProtected(true);
            using var encoder = new DirectEncoder(device, w, h, fps, Bitrate.MbpsForHeight(settings, h, w) * 1000000, Path.GetDirectoryName(exe)!, av1);
            using var tex = device.CreateTexture2D(new Texture2DDescription { Width = (uint)w, Height = (uint)h, Format = Format.NV12, ArraySize = 1, MipLevels = 1, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget });
            using var queue = new DirectQueue(wide ? 60 : frames, DirectEncoder.Release);
            using var raw = File.Create(FileAt("raw.nut"));
            using var direct = File.Create(FileAt("direct.nut"));
            var original = new NutMux(w, h, fps);
            var mux = new NutMux(w, h, fps, !av1, av1 ? encoder.Header : null);
            original.WriteHeader(raw);
            mux.WriteHeader(direct);
            var writer = Task.Run(() =>
            {
                try { queue.Drain((frame, t) => { if (t == 1000000) Thread.Sleep(45); encoder.Send(frame, t, mux, direct); }, token); }
                catch { timeout.Cancel(); throw; }
            });
            var b = new byte[w * h * 3 / 2];
            Array.Fill(b, (byte)128);
            var pinned = GCHandle.Alloc(b, GCHandleType.Pinned);
            try
            {
                for (int i = 0; i < frames; i++)
                {
                    long pts = (long)Math.Round(i * 1000000d / fps);
                    bool repeat = i > 0 && i % 47 == 0;
                    if (!repeat)
                    {
                        Array.Fill(b, (byte)(16 + i % 210), i * 113 % (w * h - w * 12), w * 12);
                        context.UpdateSubresource(tex, 0, null, pinned.AddrOfPinnedObject(), (uint)w, 0);
                    }
                    if (!wide) original.WriteFrame(raw, b, pts);
                    queue.Post(repeat ? 0 : encoder.Copy(context, tex), pts, token);
                    Assert.False(queue.Dropped);
                    Thread.Sleep(wide ? 9 : 5);
                }
            }
            finally { pinned.Free(); queue.Complete(); await writer; }
        }
        double[]? reference = null;
        foreach (var name in wide ? new[] { "direct" } : new[] { "direct", "raw" })
        {
            var args = CaptureArguments.Record(settings, EncoderKind.Nvenc, w, h, FileAt(name + ".nut"), silence, silence, silence, d3dUpload: name == "raw", direct: name == "direct").ToList();
            args[^1] = FileAt(name + (av1 ? ".fmp4" : ".ts"));
            args.Insert(0, "-y");
            if (name == "direct")
            {
                // Exercise FFmpeg's non-seekable input, including startup probing.
                var id = "RipClipTest" + Guid.NewGuid().ToString("N");
                using var pipe = new NamedPipeServerStream(id, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                args[args.IndexOf(FileAt("direct.nut"))] = @"\\.\pipe\" + id;
                var read = Task.Run(() =>
                {
                    try { FfmpegRun.Run(exe, args, token); }
                    catch { timeout.Cancel(); throw; }
                });
                try
                {
                    await pipe.WaitForConnectionAsync(token);
                    using var input = File.OpenRead(FileAt("direct.nut"));
                    await input.CopyToAsync(pipe, token);
                }
                finally
                {
                    pipe.Dispose();
                    await read;
                }
            }
            else FfmpegRun.Run(exe, args, token);
            IClipBuffer ts = av1 ? new Mp4Ring(10, 32L << 20) : new TsRing(10, 32L << 20);
            var bytes = File.ReadAllBytes(args[^1]);
            for (int start = 0; start < bytes.Length; start += 8191)
                ts.Append(bytes.AsSpan(start, Math.Min(bytes.Length - start, 8191)));
            var early = ts.Snapshot(1.25);
            Assert.InRange(early.VideoFrames, fps, fps * 2);
            var snapshot = ts.Snapshot();
            Assert.Equal(av1 ? frames : frames - 1, snapshot.VideoFrames);
            using (var output = File.Create(FileAt("save.ts"))) snapshot.WriteTo(output);
            var file = FileAt(name + ".mp4");
            FfmpegRun.Run(exe, CaptureArguments.Remux(FileAt("save.ts"), file, ["Game", "Microphone", "Discord"]), token);
            FfmpegRun.Run(exe, ["-nostdin", "-v", "error", "-xerror", "-i", file, "-map", "0", "-f", "null", "-"], token);
            FfmpegRun.Run(exe, ["-y", "-i", file, "-map", "0:v", "-f", "hash", FileAt(name + ".hash")], token);
            using (var timing = FfmpegRun.Start(FfmpegLocator.ProbeBeside(exe)!,
                ["-v", "error", "-select_streams", "v", "-show_entries", "packet=pts_time",
                 "-of", "csv=p=0", file], true))
            {
                var pts = (await timing.StandardOutput.ReadToEndAsync(token))
                    .Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                await timing.WaitForExitAsync(token);
                Assert.Equal(av1 ? frames : frames - 1, pts.Length);
                for (int i = 1; i < pts.Length; i++)
                    Assert.InRange(Math.Abs(pts[i] - pts[0] - (double)i / fps), 0, 0.0001);
                if (reference != null)
                    for (int i = 0; i < pts.Length; i++)
                        Assert.InRange(Math.Abs(pts[i] - reference[i]), 0, .0001);
                reference = pts;
            }
            using var probe = FfmpegRun.Start(FfmpegLocator.ProbeBeside(exe)!, ["-v", "error", "-show_entries", "stream=codec_name", "-of", "csv=p=0", file], true);
            string streams = await probe.StandardOutput.ReadToEndAsync(token);
            await probe.WaitForExitAsync(token);
            Assert.Equal(new[] { av1 ? "av1" : "h264", "aac", "aac", "aac" }, streams.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        }
        if (!av1) Assert.Equal(File.ReadAllText(FileAt("raw.hash")), File.ReadAllText(FileAt("direct.hash")));
    }
}

namespace RipClipShip.Capture;

public static class CaptureArguments
{
    public static IReadOnlyList<string> Record(
        AppSettings settings,
        EncoderKind encoder,
        int width,
        int height,
        string? microphone,
        string? gamePipe = null,
        string? discordPipe = null,
        bool gpuScale = true,
        int monitorIndex = -1,
        GrabRect? crop = null)
    {
        var fps = settings.FrameRate;
        var kbps = settings.EffectiveMbps * 1000;
        var monitor = monitorIndex >= 0 ? monitorIndex : settings.MonitorIndex;
        var graph = Grab(monitor, fps, crop) + "," + VideoScale(encoder, width, height, gpuScale) + "[v]";
        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "warning",
            "-nostdin",
        };
        var chains = new List<string>();
        var titles = new List<string>();
        var input = 0;

        if (!string.IsNullOrEmpty(gamePipe))
            AddPcm(args, gamePipe);
        else
        {
            args.Add("-f");
            args.Add("lavfi");
            args.Add("-i");
            args.Add("anullsrc=channel_layout=stereo:sample_rate=48000");
        }
        Take(chains, titles, ref input, "Game", string.IsNullOrEmpty(gamePipe) ? settings.GameVolume : 100);

        if (!string.IsNullOrEmpty(microphone))
        {
            AddPcm(args, microphone);
            Take(chains, titles, ref input, "Microphone", 100);
        }

        if (!string.IsNullOrEmpty(discordPipe))
        {
            AddPcm(args, discordPipe);
            Take(chains, titles, ref input, "Discord", 100);
        }

        args.Add("-filter_complex");
        args.Add(graph + ";" + string.Join(';', chains));
        args.Add("-map");
        args.Add("[v]");
        for (var i = 0; i < titles.Count; i++)
        {
            args.Add("-map");
            args.Add("[a" + i + "]");
        }

        args.AddRange(VideoEncoder(encoder, kbps, discord: false));
        args.Add("-c:a");
        args.Add("aac");
        args.Add("-b:a");
        args.Add("160k");
        args.Add("-ar");
        args.Add("48000");
        args.Add("-ac");
        args.Add("2");
        for (var i = 0; i < titles.Count; i++)
        {
            args.Add("-metadata:s:a:" + i);
            args.Add("title=" + titles[i]);
        }
        // 1 second GOP, no B-frames, so a saved cut can stream-copy on a second boundary.
        args.Add("-g");
        args.Add(fps.ToString());
        args.Add("-bf");
        args.Add("0");
        args.Add("-fps_mode");
        args.Add("cfr");
        args.Add("-f");
        args.Add("mpegts");
        args.Add("-muxdelay");
        args.Add("0");
        args.Add("-muxpreload");
        args.Add("0");
        args.Add("pipe:1");
        return args;
    }

    public static IReadOnlyList<string> Remux(string transportStream, string mp4) =>
    [
        "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
        "-i", transportStream,
        "-c", "copy",
        "-avoid_negative_ts", "make_zero",
        "-movflags", "+faststart",
        mp4,
    ];

    public static IReadOnlyList<string> TrimCopy(string source, string dest, double startSeconds, double endSeconds) =>
    [
        "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
        "-ss", startSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
        "-to", endSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
        "-i", source,
        "-c", "copy",
        "-avoid_negative_ts", "make_zero",
        "-movflags", "+faststart",
        dest,
    ];

    public static IReadOnlyList<string> Fit(
        string source,
        string dest,
        EncoderKind encoder,
        long videoBitsPerSecond,
        IReadOnlyList<int>? audioTracks = null,
        double startSeconds = 0,
        double endSeconds = 0)
    {
        var tracks = audioTracks == null || audioTracks.Count == 0 ? [0] : audioTracks;
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
        };
        if (endSeconds > startSeconds)
        {
            if (startSeconds > 0.0005)
            {
                args.Add("-ss");
                args.Add(startSeconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
            }

            args.Add("-i");
            args.Add(source);
            args.Add("-t");
            args.Add((endSeconds - startSeconds).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            args.Add("-i");
            args.Add(source);
        }
        if (tracks.Count == 1)
        {
            args.Add("-map");
            args.Add("0:v:0");
            args.Add("-map");
            args.Add("0:a:" + tracks[0] + "?");
        }
        else
        {
            var inputs = string.Join("", tracks.Select(t => $"[0:a:{t}]"));
            args.Add("-filter_complex");
            args.Add($"{inputs}amix=inputs={tracks.Count}:duration=longest:normalize=0[a]");
            args.Add("-map");
            args.Add("0:v:0");
            args.Add("-map");
            args.Add("[a]");
        }

        args.AddRange(VideoEncoder(encoder, Math.Max(150, videoBitsPerSecond / 1000), discord: true));
        args.Add("-pix_fmt");
        args.Add("yuv420p");
        args.Add("-c:a");
        args.Add("aac");
        args.Add("-b:a");
        args.Add("128k");
        args.Add("-ac");
        args.Add("2");
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(dest);
        return args;
    }

    private static void AddPcm(List<string> args, string pipe)
    {
        args.Add("-f");
        args.Add("s16le");
        args.Add("-ar");
        args.Add("48000");
        args.Add("-ac");
        args.Add("2");
        args.Add("-thread_queue_size");
        args.Add("1024");
        args.Add("-i");
        args.Add(pipe);
    }

    private static void Take(List<string> chains, List<string> titles, ref int input, string title, int volumePercent)
    {
        var volume = (Math.Clamp(volumePercent, 0, 200) / 100d).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var index = titles.Count;
        chains.Add($"[{input}:a]volume={volume}[a{index}]");
        titles.Add(title);
        input++;
    }

    private static readonly object ScaleGate = new();
    private static string? _scaleKey;
    private static bool _gpuScale;

    public static bool GpuScaleWorks(string ffmpeg, EncoderKind encoder, int monitor, int width, int height)
    {
        var key = encoder + "|" + monitor + "|" + width + "x" + height;
        lock (ScaleGate)
        {
            if (_scaleKey == key)
                return _gpuScale;
        }

        var works = Probe(ffmpeg, encoder, monitor, width, height);
        lock (ScaleGate)
        {
            _scaleKey = key;
            _gpuScale = works;
        }

        return works;
    }

    public static string Grab(int monitor, int fps, GrabRect? crop)
    {
        var text = $"ddagrab=output_idx={monitor}:framerate={fps}:draw_mouse=0";
        if (crop is { } area)
            text += $":offset_x={area.OffsetX}:offset_y={area.OffsetY}:video_size={area.Width}x{area.Height}";
        return text;
    }

    public static string VideoScale(EncoderKind encoder, int width, int height, bool gpu)
    {
        if (!gpu)
            return $"hwdownload,format=bgra,scale={width}:{height}:flags=fast_bilinear,format=nv12";
        return encoder switch
        {
            EncoderKind.Nvenc => $"hwmap=derive_device=cuda,scale_cuda={width}:{height}:format=nv12",
            EncoderKind.Qsv => $"hwmap=derive_device=qsv,scale_qsv={width}:{height}:format=nv12",
            _ => $"hwmap=derive_device=d3d11va,scale_d3d11={width}:{height}:format=nv12",
        };
    }

    private static bool Probe(string ffmpeg, EncoderKind encoder, int monitor, int width, int height)
    {
        var graph = $"ddagrab=output_idx={monitor}:framerate=30:draw_mouse=0,{VideoScale(encoder, width, height, gpu: true)}[v]";
        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-nostdin",
            "-filter_complex", graph,
            "-map", "[v]",
        };
        args.AddRange(VideoEncoder(encoder, 4000, discord: false));
        args.Add("-t");
        args.Add("0.4");
        args.Add("-f");
        args.Add("null");
        args.Add("-");
        try
        {
            using var process = FfmpegRun.Start(ffmpeg, args, redirectStdout: false);
            _ = Task.Run(() => process.StandardError.ReadToEnd());
            if (!process.WaitForExit(5000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // The probe already failed if it would not exit.
                }

                return false;
            }

            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<string> VideoEncoder(EncoderKind encoder, long kbps, bool discord)
    {
        var rate = kbps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        switch (encoder)
        {
            case EncoderKind.Amf:
                yield return "-c:v";
                yield return "h264_amf";
                yield return "-quality";
                yield return "balanced";
                yield return "-rc";
                yield return "cbr";
                yield return "-b:v";
                yield return rate + "k";
                break;
            case EncoderKind.Qsv:
                yield return "-c:v";
                yield return "h264_qsv";
                yield return "-b:v";
                yield return rate + "k";
                yield return "-maxrate";
                yield return rate + "k";
                yield return "-bufsize";
                yield return rate + "k";
                break;
            default:
                yield return "-c:v";
                yield return "h264_nvenc";
                yield return "-preset";
                yield return discord ? "p5" : "p4";
                yield return "-tune";
                yield return "ll";
                yield return "-rc";
                yield return "cbr";
                yield return "-b:v";
                yield return rate + "k";
                yield return "-maxrate";
                yield return rate + "k";
                yield return "-bufsize";
                yield return rate + "k";
                yield return "-profile:v";
                yield return "high";
                if (!discord)
                {
                    yield return "-forced-idr";
                    yield return "1";
                }
                break;
        }
    }
}

namespace RipClipShip.Capture;

public static class CaptureArguments
{
    public static IReadOnlyList<string> Record(
        AppSettings settings,
        EncoderKind encoder,
        int width,
        int height,
        string framePipe,
        string? microphone,
        string? gamePipe = null,
        string? discordPipe = null,
        bool d3dUpload = false, bool direct = false)
    {
        if (direct && (settings.Codec is not ("H.264" or "AV1") || encoder != EncoderKind.Nvenc))
            throw new ArgumentException("Direct encoding requires H.264 or AV1 NVENC.");
        var fps = settings.FrameRate;
        var kbps = Bitrate.MbpsForHeight(settings, height, width) * 1000;
        // One raw frame is larger than a tiny probe. FFmpeg then misses the frame
        // rate and the encoder budgets bits as if the clip were a million fps.
        var probe = direct ? 262144 : Math.Max(1, width) * Math.Max(1, height) * 3 / 2 * 8 + 65536;
        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "warning",
            "-nostdin",
            "-f", "nut",
            "-color_range", "tv",
            "-colorspace", "bt709",
            "-color_primaries", "bt709",
            "-color_trc", "bt709",
            "-probesize", probe.ToString(),
            "-analyzeduration", "0",
            "-thread_queue_size", "8",
            "-i", framePipe,
        };
        // Experimental NVENC path. Keep the original input timestamps, queues
        // and encoder settings. The default D3D adapter may differ on hybrid PCs.
        var upload = !direct && d3dUpload && encoder == EncoderKind.Nvenc && settings.Codec == "H.264";
        if (upload)
            args.InsertRange(0, new[] { "-init_hw_device", "d3d11va=gpu", "-filter_hw_device", "gpu" });

        var chains = new List<string>();
        var titles = new List<string>();
        var input = 1;

        if (!string.IsNullOrEmpty(gamePipe))
            AddPcm(args, gamePipe);
        else
        {
            args.Add("-f");
            args.Add("lavfi");
            args.Add("-analyzeduration");
            args.Add("0");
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
        args.Add(string.Join(';', chains));
        args.Add("-map");
        args.Add("0:v:0");
        for (var i = 0; i < titles.Count; i++)
        {
            args.Add("-map");
            args.Add("[a" + i + "]");
        }

        var av1 = settings.Codec == "AV1";
        if (upload)
            args.AddRange(new[] { "-vf", "hwupload" });
        if (direct) args.AddRange(["-c:v", "copy"]);
        else args.AddRange(VideoEncoder(encoder, kbps, discord: false, av1));
        args.AddRange(ColorMetadata(av1));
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
        if (!direct)
        {
            // 1 second GOP, no B-frames, so a saved cut can stream-copy on a second boundary.
            args.Add("-g");
            args.Add(fps.ToString());
            args.Add("-bf");
            args.Add("0");
            // Keep the clock time on each frame. A stall then holds the last picture
            // instead of packing the frames together and playing fast.
            args.Add("-force_key_frames");
            args.Add("expr:gte(t,n_forced*1)");
            args.Add("-fps_mode");
            args.Add("passthrough");
        }
        if (settings.Codec == "AV1")
        {
            // MPEG-TS from this FFmpeg build does not carry AV1.
            // A keyframe fragment stays inside ffmpeg until the next keyframe, so the
            // clip ends up to a second before the button. One fragment per frame
            // writes the picture as soon as it is encoded. Same at 30, 60, and 120.
            args.Add("-f");
            args.Add("mp4");
            args.Add("-movflags");
            // Flush on the next timestamp. With interleaved AAC, frag_every_frame
            // can shift video timestamps and duplicate the final DTS on FFmpeg 8.
            args.Add("delay_moov+default_base_moof");
            args.AddRange(["-frag_duration", "1"]);
        }
        else
        {
            args.Add("-f");
            args.Add("mpegts");
            args.Add("-muxdelay");
            args.Add("0");
            args.Add("-muxpreload");
            args.Add("0");
        }

        args.Add("-flush_packets");
        args.Add("1");
        args.Add("pipe:1");
        return args;
    }

    public static IReadOnlyList<string> Remux(string transportStream, string mp4, IReadOnlyList<string>? titles = null)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
            "-i", transportStream,
            "-map", "0",
            "-c", "copy",
            "-avoid_negative_ts", "make_zero",
        };
        AddTitles(args, titles);
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(mp4);
        return args;
    }

    public static IReadOnlyList<string> CopyFile(string source, string dest, IReadOnlyList<string>? titles = null)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
            "-i", source,
            "-map", "0",
            "-c", "copy",
            "-avoid_negative_ts", "make_zero",
        };
        AddTitles(args, titles);
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(dest);
        return args;
    }

    public static IReadOnlyList<string> TrimCopy(string source, string dest, double startSeconds, double endSeconds, IReadOnlyList<string>? titles = null)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
            "-ss", startSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "-to", endSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "-i", source,
            "-map", "0",
            "-c", "copy",
            "-avoid_negative_ts", "make_zero",
        };
        AddTitles(args, titles);
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(dest);
        return args;
    }

    private static void AddTitles(List<string> args, IReadOnlyList<string>? titles)
    {
        if (titles == null)
            return;
        for (var i = 0; i < titles.Count; i++)
        {
            args.Add("-metadata:s:a:" + i);
            args.Add("title=" + titles[i]);
        }
    }

    public static IReadOnlyList<string> Fit(
        string source,
        string dest,
        EncoderKind encoder,
        long videoBitsPerSecond,
        IReadOnlyList<int>? audioTracks = null,
        double startSeconds = 0,
        double endSeconds = 0,
        string codec = "H.264",
        bool copyVideo = false, bool verifiedCut = false, bool gpuDecode = false, int sideCrop = 0)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
        };
        // The full-size path needs no CPU filters. Keep scaled exports on the
        // existing quality preset, and never initialize a decoder for stream copy.
        // A partial stream copy needs an independently verified random-access point.
        copyVideo &= sideCrop == 0 && (verifiedCut || (startSeconds == 0 && endSeconds == 0));
        var fast = sideCrop == 0 && !copyVideo && encoder != EncoderKind.None &&
            Bitrate.DiscordPicture(videoBitsPerSecond, codec == "AV1").MaxHeight == 0;
        gpuDecode &= fast;
        if (gpuDecode)
        {
            switch (encoder)
            {
                case EncoderKind.Nvenc:
                    args.AddRange(["-hwaccel", "cuda", "-hwaccel_output_format", "cuda"]);
                    break;
                case EncoderKind.Amf:
                    // On hybrid PCs the default D3D adapter may be the integrated GPU.
                    args.AddRange(["-init_hw_device", "d3d11va=amd:,vendor_id=0x1002",
                        "-hwaccel", "d3d11va", "-hwaccel_device", "amd", "-hwaccel_output_format", "d3d11"]);
                    break;
                case EncoderKind.Qsv:
                    args.AddRange(["-hwaccel", "qsv", "-hwaccel_output_format", "qsv", "-extra_hw_frames", "64"]);
                    break;
            }
        }
        if (startSeconds > 0)
        {
            args.Add("-ss");
            args.Add(startSeconds.ToString("0.000###", System.Globalization.CultureInfo.InvariantCulture));
        }
        args.Add("-i");
        args.Add(source);
        if (endSeconds > startSeconds)
        {
            args.Add("-t");
            args.Add((endSeconds - startSeconds).ToString("0.000###", System.Globalization.CultureInfo.InvariantCulture));
        }
        args.AddRange(["-map", "0:v:0"]);
        if (copyVideo)
        {
            args.AddRange(["-c:v", "copy"]);
        }
        else
        {
            var av1 = codec == "AV1";
            var crop = $"crop=iw-{2 * sideCrop}:ih:{sideCrop}:0";
            var (height, fps) = Bitrate.DiscordPicture(videoBitsPerSecond, av1);
            if (height > 0)
            {
                // Keep the tier's pixel budget on ultrawides. Match DiscordEstimate.FitPicture.
                var pixels = height * 16 / 9 * height;
                var scale = $"min(1,min({height}/ih,min({FrameSize.EncoderLimit(codec)}/iw,sqrt({pixels}/(iw*ih)))))";
                string Dimension(string axis) => $"max(2,2*round({axis}*{scale}/2))";
                args.Add("-vf");
                args.Add($"fps='if(gt(source_fps,0),min(source_fps,{fps}),{fps})'," +
                    (sideCrop > 0 ? crop + "," : "") +
                    $"scale=w='{Dimension("iw")}':h='{Dimension("ih")}':flags=lanczos");
            }
            else if (sideCrop > 0) args.AddRange(["-vf", crop]);
            args.AddRange(VideoEncoder(encoder, Math.Max(Bitrate.MinimumVideoBits, videoBitsPerSecond) / 1000, discord: true, av1, fast));
            args.AddRange(ColorMetadata(av1));
            if (!gpuDecode) args.AddRange(["-pix_fmt", encoder == EncoderKind.Qsv ? "nv12" : "yuv420p"]);
            args.AddRange(["-fps_mode", "passthrough"]);
        }

        // Trim AAC on the decoded timeline, including when the picture can be copied.
        AddSelectedAudio(args, audioTracks, copyVideo && !verifiedCut);
        args.AddRange(["-movflags", "+faststart", "-f", "mp4", dest]);
        return args;
    }

    private static void AddSelectedAudio(List<string> args, IReadOnlyList<int>? audioTracks, bool copyVideo)
    {
        if (audioTracks is { Count: 0 })
        {
            args.Add("-an");
        }
        else
        {
            if (audioTracks is { Count: > 1 })
            {
                var inputs = string.Concat(audioTracks.Select(t => $"[0:a:{t}]"));
                args.Add("-filter_complex");
                args.Add($"{inputs}amix=inputs={audioTracks.Count}:duration=longest:normalize=0[a]");
                args.AddRange(["-map", "[a]"]);
            }
            else
            {
                args.Add("-map");
                args.Add(audioTracks == null ? "0:a:0?" : $"0:a:{audioTracks[0]}");
            }

            // Masters already have stereo AAC. Only a mix or a new size/trim
            // budget needs another audio encode.
            if (copyVideo && audioTracks is not { Count: > 1 })
                args.AddRange(["-c:a", "copy"]);
            else
                args.AddRange(["-c:a", "aac", "-b:a", "128k", "-ac", "2"]);
        }
    }

    private static void AddPcm(List<string> args, string pipe)
    {
        args.Add("-f");
        args.Add("s16le");
        args.Add("-ar");
        args.Add("48000");
        args.Add("-ac");
        args.Add("2");
        // Raw audio is fully described. The default probe reads for seconds before the screen grab starts, so the hotkey finds an empty buffer.
        args.Add("-probesize");
        args.Add("32");
        args.Add("-analyzeduration");
        args.Add("0");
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

    private static IEnumerable<string> ColorMetadata(bool av1)
    {
        // setparams on a filter does not reach the H.264 headers. The player reads these.
        if (!av1)
        {
            yield return "-bsf:v";
            yield return "h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=0";
        }
        yield return "-colorspace";
        yield return "bt709";
        yield return "-color_primaries";
        yield return "bt709";
        yield return "-color_trc";
        yield return "bt709";
        yield return "-color_range";
        yield return "tv";
    }

    private static IEnumerable<string> VideoEncoder(EncoderKind encoder, long kbps, bool discord, bool av1, bool fast = false)
    {
        var rate = kbps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var name = FfmpegRun.VideoCodecName(encoder, av1);
        var export = discord;
        switch (encoder)
        {
            case EncoderKind.Amf:
                yield return "-c:v";
                yield return name;
                yield return "-quality";
                yield return export && !fast ? "quality" : "balanced";
                yield return "-rc";
                yield return "cbr";
                yield return "-b:v";
                yield return rate + "k";
                break;
            case EncoderKind.Qsv:
                yield return "-c:v";
                yield return name;
                if (export)
                {
                    yield return "-preset";
                    yield return fast ? "medium" : "slow";
                }
                yield return "-b:v";
                yield return rate + "k";
                yield return "-maxrate";
                yield return rate + "k";
                yield return "-bufsize";
                yield return rate + "k";
                break;
            default:
                yield return "-c:v";
                yield return name;
                yield return "-preset";
                yield return fast ? "p4" : export ? "p7" : av1 ? "p5" : "p4";
                yield return "-tune";
                yield return av1 || export ? "hq" : "ll";
                yield return "-rc";
                yield return export ? "vbr" : "cbr";
                yield return "-b:v";
                yield return rate + "k";
                yield return "-maxrate";
                yield return (export ? kbps * 3 / 2 : kbps).ToString(System.Globalization.CultureInfo.InvariantCulture) + "k";
                yield return "-bufsize";
                yield return (export ? kbps * 2 : kbps).ToString(System.Globalization.CultureInfo.InvariantCulture) + "k";
                if (av1 || export)
                {
                    yield return "-spatial-aq";
                    yield return "1";
                }
                if (av1)
                {
                    yield return "-temporal-aq";
                    yield return "1";
                }
                if (export)
                {
                    yield return "-multipass";
                    yield return fast ? "disabled" : "fullres";
                }

                if (!av1)
                {
                    yield return "-profile:v";
                    yield return "high";
                }

                if (!discord)
                {
                    // hq holds frames for lookahead. The clip has to include the frame
                    // that was on screen when the button was pressed.
                    yield return "-delay";
                    yield return "0";
                    yield return "-forced-idr";
                    yield return "1";
                }
                break;
        }
    }
}

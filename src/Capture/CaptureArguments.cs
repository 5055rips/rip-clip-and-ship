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
        string? discordPipe = null)
    {
        var fps = settings.FrameRate;
        var kbps = Bitrate.MbpsForHeight(settings, height) * 1000;
        // One raw frame is larger than a tiny probe. FFmpeg then misses the frame
        // rate and the encoder budgets bits as if the clip were a million fps.
        var probe = Math.Max(1, width) * Math.Max(1, height) * 3 / 2 * 8 + 65536;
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
        args.AddRange(VideoEncoder(encoder, kbps, discord: false, av1));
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
        if (settings.Codec == "AV1")
        {
            // MPEG-TS from this FFmpeg build does not carry AV1.
            // A keyframe fragment stays inside ffmpeg until the next keyframe, so the
            // clip ends up to a second before the button. One fragment per frame
            // writes the picture as soon as it is encoded. Same at 30, 60, and 120.
            args.Add("-f");
            args.Add("mp4");
            args.Add("-movflags");
            args.Add("frag_every_frame+empty_moov+default_base_moof");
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
        bool copyVideo = false)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
        };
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
        // Never seek into a GOP in copy mode. A full clip is passed without trim points.
        copyVideo = copyVideo && startSeconds == 0 && endSeconds == 0;
        if (copyVideo)
        {
            args.AddRange(["-c:v", "copy"]);
        }
        else
        {
            var av1 = codec == "AV1";
            var (height, fps) = Bitrate.DiscordPicture(videoBitsPerSecond, av1);
            if (height > 0)
            {
                // Limit both axes for ultrawide gameplay. Drop excess frames before
                // scaling, and never raise the cadence of an already slower recording.
                var width = height * 16 / 9;
                args.Add("-vf");
                args.Add($"fps='if(gt(source_fps,0),min(source_fps,{fps}),{fps})'," +
                    $"scale=w='min(iw,{width})':h='min(ih,{height})':force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos");
            }
            args.AddRange(VideoEncoder(encoder, Math.Max(Bitrate.MinimumVideoBits, videoBitsPerSecond) / 1000, discord: true, av1));
            args.AddRange(ColorMetadata(av1));
            args.AddRange(["-pix_fmt", "yuv420p", "-fps_mode", "passthrough"]);
        }

        AddSelectedAudio(args, audioTracks, copyVideo, 0);
        args.AddRange(["-movflags", "+faststart", "-f", "mp4", dest]);
        return args;
    }

    // Reuse the playable H.264 picture. Always take the chosen audio from
    // the original master, not a previous preview's flattened mix.
    internal static IReadOnlyList<string> RemixPreview(string source, string video, string dest, IReadOnlyList<int> tracks)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-nostdin", "-i", video };
        if (source != video)
            args.AddRange(["-i", source]);
        args.AddRange(["-map", "0:v:0", "-c:v", "copy"]);
        AddSelectedAudio(args, tracks, true, source == video ? 0 : 1);
        args.Add(dest);
        return args;
    }

    private static void AddSelectedAudio(List<string> args, IReadOnlyList<int>? audioTracks, bool copyVideo, int input)
    {
        if (audioTracks is { Count: 0 })
        {
            args.Add("-an");
        }
        else
        {
            if (audioTracks is { Count: > 1 })
            {
                var inputs = string.Concat(audioTracks.Select(t => $"[{input}:a:{t}]"));
                args.Add("-filter_complex");
                args.Add($"{inputs}amix=inputs={audioTracks.Count}:duration=longest:normalize=0[a]");
                args.AddRange(["-map", "[a]"]);
            }
            else
            {
                args.Add("-map");
                args.Add(audioTracks == null ? $"{input}:a:0?" : $"{input}:a:{audioTracks[0]}");
            }

            // Masters already have stereo AAC. Only a mix or a new size/trim
            // budget needs another audio encode.
            if (copyVideo && audioTracks is not { Count: > 1 })
                args.AddRange(["-c:a", "copy"]);
            else
                args.AddRange(["-c:a", "aac", "-b:a", "128k", "-ac", "2"]);
        }

    }

    // The editor player cannot open AV1, and it plays no sound when a file has more than one audio track.
    // This H.264 copy is only for that preview. Several tracks are mixed into one.
    public static IReadOnlyList<string> Preview(string source, string dest, EncoderKind encoder, bool hardwareDecode, int kbps = 16000, int audioTracks = 1, int maxHeight = 0)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
        };
        if (hardwareDecode)
        {
            args.Add("-c:v");
            args.Add(encoder switch
            {
                EncoderKind.Amf => "av1_amf",
                EncoderKind.Qsv => "av1_qsv",
                _ => "av1_cuvid",
            });
        }

        args.Add("-i");
        args.Add(source);
        AddPreviewAudio(args, audioTracks, mixOnly: false);
        // The editor player shows studio black (16) as gray. Expand to full range so black stays black.
        args.Add("-vf");
        args.Add(maxHeight > 0
            ? $"scale=w=-2:h='min(ih,{Math.Max(2, maxHeight & ~1)})':in_range=tv:out_range=pc"
            : "scale=in_range=tv:out_range=pc");
        args.AddRange(VideoEncoder(encoder, Math.Clamp(kbps, 6000, 40000), discord: true, av1: false, fast: true));
        args.Add("-bsf:v");
        args.Add("h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=1");
        args.Add("-colorspace");
        args.Add("bt709");
        args.Add("-color_primaries");
        args.Add("bt709");
        args.Add("-color_trc");
        args.Add("bt709");
        args.Add("-color_range");
        args.Add("pc");
        AddPreviewAudioCodec(args, audioTracks);
        // A keyframe every quarter second, so dragging the playhead can show that frame.
        args.Add("-g");
        args.Add("15");
        args.Add("-bf");
        args.Add("0");
        args.Add("-fps_mode");
        args.Add("passthrough");
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(dest);
        return args;
    }

    // H.264 clips already play. The editor still needs one audio track.
    public static IReadOnlyList<string> PreviewMix(string source, string dest, int audioTracks)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-nostdin",
            "-i", source,
        };
        AddPreviewAudio(args, audioTracks, mixOnly: true);
        args.Add("-c:v");
        args.Add("copy");
        AddPreviewAudioCodec(args, audioTracks);
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(dest);
        return args;
    }

    private static void AddPreviewAudio(List<string> args, int audioTracks, bool mixOnly)
    {
        if (audioTracks > 1)
        {
            var inputs = string.Concat(Enumerable.Range(0, audioTracks).Select(i => "[0:a:" + i + "]"));
            args.Add("-filter_complex");
            args.Add($"{inputs}amix=inputs={audioTracks}:duration=longest:normalize=0[a]");
            args.Add("-map");
            args.Add("0:v:0");
            args.Add("-map");
            args.Add("[a]");
            return;
        }

        args.Add("-map");
        args.Add("0:v:0");
        if (audioTracks == 1 || mixOnly)
        {
            args.Add("-map");
            args.Add("0:a:0?");
        }
    }

    private static void AddPreviewAudioCodec(List<string> args, int audioTracks)
    {
        if (audioTracks <= 0)
            return;
        args.Add("-c:a");
        if (audioTracks > 1)
        {
            args.Add("aac");
            args.Add("-b:a");
            args.Add("160k");
            args.Add("-ac");
            args.Add("2");
            return;
        }

        args.Add("copy");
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
        var export = discord && !fast;
        switch (encoder)
        {
            case EncoderKind.Amf:
                yield return "-c:v";
                yield return name;
                yield return "-quality";
                yield return fast ? "speed" : export ? "quality" : "balanced";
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
                    yield return "slow";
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
                yield return fast ? "p1" : export ? "p6" : av1 ? "p5" : "p4";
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
                    yield return "qres";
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

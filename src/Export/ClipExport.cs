namespace RipClipShip.Export;

public static class ClipExport
{
    public static string Remux(string ffmpeg, byte[] media, string mp4Path, bool fragmentedMp4 = false, IReadOnlyList<string>? titles = null)
        => Remux(ffmpeg, output => output.Write(media), mp4Path, fragmentedMp4, titles);

    public static string Remux(string ffmpeg, ClipSnapshot media, string mp4Path, bool fragmentedMp4, IReadOnlyList<string> titles)
        => Remux(ffmpeg, media.WriteTo, mp4Path, fragmentedMp4, titles);

    private static string Remux(string ffmpeg, Action<Stream> write, string mp4Path, bool fragmentedMp4, IReadOnlyList<string>? titles)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(mp4Path))!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".rip-{Guid.NewGuid():N}.part.mp4");
        using (File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            // Both live muxers are streamable. Feed the pinned pages directly:
            // no full-size snapshot allocation, sibling .ts file or second disk pass.
            var args = CaptureArguments.Remux("pipe:0", temp, titles).ToList();
            args.InsertRange(args.IndexOf("-i"), ["-f", fragmentedMp4 ? "mov" : "mpegts"]);
            using var process = FfmpegRun.Start(ffmpeg, args, redirectStdout: false, redirectStdin: true);
            var errors = process.StandardError.ReadToEndAsync();
            IOException? pipeError = null;
            try
            {
                using var input = process.StandardInput.BaseStream;
                write(input);
            }
            catch (IOException ex)
            {
                pipeError = ex;
            }
            process.WaitForExit();
            var stderr = errors.GetAwaiter().GetResult();
            if (process.ExitCode != 0 || new FileInfo(temp).Length == 0)
                throw new FfmpegException(string.IsNullOrWhiteSpace(stderr) ? "Could not save the clip." : FfmpegRun.Tail(stderr));
            if (pipeError != null)
                throw pipeError;
            File.Move(temp, mp4Path);
        }
        finally
        {
            TryDelete(temp);
        }

        return mp4Path;
    }

    public static string RemuxFile(string ffmpeg, string source, string mp4Path, IReadOnlyList<string>? titles = null)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(mp4Path))!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".rip-{Guid.NewGuid():N}.part.mp4");
        try
        {
            FfmpegRun.Run(ffmpeg, CaptureArguments.CopyFile(source, temp, titles));
            if (new FileInfo(temp).Length == 0)
                throw new FfmpegException("Could not save the clip.");
            File.Move(temp, mp4Path);
        }
        finally
        {
            TryDelete(temp);
        }

        return mp4Path;
    }

    public static string Trim(string ffmpeg, string source, string dest, double startSeconds, double endSeconds)
    {
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
        var titles = AudioTracks.Read(File.Exists(probe) ? probe : null, source).Select(track => track.Title).ToList();
        FfmpegRun.Run(ffmpeg, CaptureArguments.TrimCopy(source, dest, startSeconds, endSeconds, titles));
        return dest;
    }

    public static string Fit(string ffmpeg, EncoderKind encoder, string source, string dest, long targetBytes, double durationSeconds, IReadOnlyList<int>? audioTracks = null, double startSeconds = 0, double endSeconds = 0, string codec = "H.264", long selectionBytes = 0, double sourceDurationSeconds = 0, CancellationToken cancel = default, Action<int, int>? progress = null, bool gpuDecode = false, Action<string>? diagnostics = null, int sideCrop = 0)
    {
        cancel.ThrowIfCancellationRequested();
        const string tooLarge = "This clip won't fit the Discord limit. Shorten the selection or raise the size limit.";
        if (!double.IsFinite(startSeconds) || !double.IsFinite(endSeconds) || startSeconds < 0 ||
            (endSeconds != 0 && endSeconds <= startSeconds) || !double.IsFinite(durationSeconds) || durationSeconds <= 0)
            throw new FfmpegException("Choose a valid clip range before exporting.");
        if (targetBytes <= 0)
            throw new FfmpegException(tooLarge);

        source = Path.GetFullPath(source);
        dest = Path.GetFullPath(dest);
        var full = startSeconds == 0 && (endSeconds == 0 || (sourceDurationSeconds > 0 && endSeconds >= sourceDurationSeconds));
        var master = new FileInfo(source);
        var copyVideo = sideCrop == 0 && full && master.Exists && master.Length <= targetBytes && CompatibleVideo(ffmpeg, source, codec);
        var seconds = endSeconds > 0 ? endSeconds - startSeconds : durationSeconds;
        var (canEncode, bits, audioBits) = Bitrate.DiscordBudget(targetBytes, selectionBytes, seconds, audioTracks is not { Count: 0 });
        if (!copyVideo && !canEncode)
            throw new FfmpegException(tooLarge);
        if (!master.Exists || master.Length == 0)
            throw new FfmpegException("The original clip is missing or empty.");

        var folder = Path.GetDirectoryName(dest)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".rip-{Guid.NewGuid():N}.part");
        using (File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            if (sideCrop == 0 && !full && endSeconds > startSeconds && selectionBytes > 0 && selectionBytes <= targetBytes &&
                CompatibleVideo(ffmpeg, source, codec) &&
                DiscordTrim.TryCopy(ffmpeg, source, temp, encoder, audioTracks, startSeconds, endSeconds, targetBytes, cancel))
                return PublishExport(temp, dest);

            if (copyVideo)
            {
                FfmpegRun.Run(ffmpeg, CaptureArguments.Fit(source, temp, encoder, 0, audioTracks, codec: codec, copyVideo: true), cancel);
                if (ExportLength(temp) <= targetBytes)
                    return PublishExport(temp, dest);
            }

            bool usedFallback = false;
            for (var attempt = 0; canEncode && attempt < 4 && bits > 0; attempt++)
            {
                var pass = attempt + 1;
                progress?.Invoke(pass, 0);
                Action<long>? report = progress == null ? null : us => progress(pass, (int)Math.Clamp(us / (seconds * 10_000), 0, 99));
                var requestedGpu = gpuDecode;
                gpuDecode = RunEncodePass(gpuDecode, cancel,
                    enabled => CaptureArguments.Fit(source, temp, encoder, bits, audioTracks, startSeconds, endSeconds, codec, gpuDecode: enabled, sideCrop: sideCrop),
                    args =>
                    {
                        var hardware = args.Contains("-hwaccel");
                        if (sideCrop == 0 && requestedGpu && !hardware && Bitrate.DiscordPicture(bits, codec == "AV1").MaxHeight == 0 &&
                            encoder != EncoderKind.None)
                            usedFallback = true;
                        diagnostics?.Invoke(DescribeExport(encoder, codec, hardware, usedFallback));
                        FfmpegRun.Run(ffmpeg, args, cancel, report);
                    });
                var length = ExportLength(temp);
                if (length <= targetBytes)
                    return PublishExport(temp, dest);
                bits = Bitrate.RetryVideoBits(bits, audioBits, targetBytes, length);
            }

            throw new FfmpegException(tooLarge);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    internal static string DescribeExport(EncoderKind encoder, string codec, bool gpu, bool fallback)
    {
        var decoding = gpu ? "GPU decoding" : "CPU decoding";
        if (fallback) decoding += " (hardware attempt failed, retried with CPU decoding)";
        return $"{FfmpegRun.Describe(encoder)} | {codec} | {decoding}";
    }

    // A GPU can support encoding even when decoding this input fails.
    // Once software decoding is needed, keep it for any size-limit retries.
    internal static bool RunEncodePass(bool gpuDecode, CancellationToken cancel,
        Func<bool, IReadOnlyList<string>> build, Action<IReadOnlyList<string>> run)
    {
        cancel.ThrowIfCancellationRequested();
        var args = build(gpuDecode);
        try
        {
            run(args);
            return gpuDecode;
        }
        catch (FfmpegException) when (args.Contains("-hwaccel"))
        {
            cancel.ThrowIfCancellationRequested();
            run(build(false));
            return false;
        }
    }

    private static bool CompatibleVideo(string ffmpeg, string source, string codec)
    {
        // Our MP4 masters normally advertise the codec in the ftyp box.
        // Don't infer H.264 merely from the absence of the AV1 brand.
        Span<byte> header = stackalloc byte[64];
        using var file = File.OpenRead(source);
        var bytes = file.Read(header);
        if (bytes >= 16 && header[4..8].SequenceEqual("ftyp"u8))
        {
            var size = Math.Min((uint)bytes, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header));
            for (var offset = 8; offset + 4 <= size; offset += 4)
            {
                if (offset == 12) // Minor version, not a brand.
                    continue;
                var brand = header.Slice(offset, 4);
                if (brand.SequenceEqual("av01"u8))
                    return codec == "AV1";
                if (brand.SequenceEqual("avc1"u8))
                    return codec == "H.264";
            }
        }

        var probe = FfmpegLocator.ProbeBeside(ffmpeg);
        if (probe == null)
            return false;
        using var process = FfmpegRun.Start(probe,
            ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name", "-of", "csv=p=0", source],
            redirectStdout: true);
        var output = process.StandardOutput.ReadToEndAsync();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        var name = output.GetAwaiter().GetResult().Trim();
        return process.ExitCode == 0 && ((codec == "AV1" && name == "av1") || (codec == "H.264" && name == "h264"));
    }

    private static long ExportLength(string temp)
    {
        var length = new FileInfo(temp).Length;
        return length > 0 ? length : throw new FfmpegException("FFmpeg produced an empty Discord copy.");
    }

    internal static string PublishExport(string temp, string dest)
    {
        // Keep the -discord suffix so the gallery doesn't list renamed exports
        // as new masters. File.Move without overwrite also handles concurrent saves.
        const string suffix = "-discord";
        var stem = Path.GetFileNameWithoutExtension(dest);
        if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            stem = stem[..^suffix.Length];
        var candidate = dest;
        for (var number = 2; ; number++)
        {
            try
            {
                File.Move(temp, candidate);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate))
            {
                candidate = Path.Combine(Path.GetDirectoryName(dest)!, $"{stem} ({number}){suffix}.mp4");
            }
        }
    }

    public static byte[]? Frame(string ffmpeg, string video, int maxWidth = 1920)
    {
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(video))
            return null;
        try
        {
            // The instant the recording starts is often a black frame. One second in is the picture.
            var picture = Grab(ffmpeg, video, "1", maxWidth);
            return picture ?? Grab(ffmpeg, video, "0", maxWidth);
        }
        catch (Exception ex) when (ex is IOException or FfmpegException)
        {
            return null;
        }
    }

    internal static byte[]? Grab(string ffmpeg, string video, string seconds, int maxWidth)
    {
        using var process = FfmpegRun.Start(ffmpeg, Still(video, seconds, maxWidth), redirectStdout: true);
        var stderr = Task.Run(() => process.StandardError.ReadToEnd());
        using var copy = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(copy);
        process.WaitForExit();
        stderr.Wait(2000);
        if (process.ExitCode != 0 || copy.Length == 0)
            return null;
        return copy.ToArray();
    }

    public static IReadOnlyList<string> Still(string video, string seconds = "1", int maxWidth = 1920) =>
    [
        "-hide_banner",
        "-loglevel", "error",
        "-nostdin",
        "-ss", seconds,
        "-i", video,
        "-frames:v", "1",
        "-vf", $"scale=min({maxWidth}\\,iw):-2",
        "-q:v", "2",
        "-f", "image2pipe",
        "-c:v", "mjpeg",
        "pipe:1",
    ];

    public static void CopyFileToClipboard(string path)
    {
        var files = new System.Collections.Specialized.StringCollection { path };
        var data = new System.Windows.DataObject();
        data.SetFileDropList(files);
        System.Windows.Clipboard.SetDataObject(data, copy: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // The temp transport stream can be removed later.
        }
    }
}

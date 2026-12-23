using System.Diagnostics;
using System.Text;

namespace RipClipShip.Capture;

public enum EncoderKind
{
    None,
    Nvenc,
    Amf,
    Qsv,
}

public sealed class FfmpegException : Exception
{
    public FfmpegException(string message) : base(message)
    {
    }
}

public static class FfmpegLocator
{
    public static string? Find()
    {
        foreach (var path in Candidates())
        {
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    public static string InstallDirectory()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        if (CanWrite(beside))
            return beside;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RipClipShip", "ffmpeg");
    }

    private static IEnumerable<string> Candidates()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        yield return Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RipClipShip", "ffmpeg", "ffmpeg.exe");
    }

    private static bool CanWrite(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? ProbeBeside(string ffmpeg)
    {
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
        return File.Exists(probe) ? probe : null;
    }
}

public static class FfmpegRun
{
    public static Process Start(string ffmpeg, IReadOnlyList<string> args, bool redirectStdout, bool redirectStdin = false)
    {
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = redirectStdout,
            RedirectStandardInput = redirectStdin,
            WorkingDirectory = Path.GetDirectoryName(ffmpeg) ?? AppContext.BaseDirectory,
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        var process = Process.Start(start) ?? throw new FfmpegException("FFmpeg did not start.");
        return process;
    }

    public static void Run(string ffmpeg, IReadOnlyList<string> args, CancellationToken cancel = default,
        Action<long>? outputTime = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (outputTime != null) args = ["-progress", "pipe:1", "-nostats", .. args];
        using var process = Start(ffmpeg, args, redirectStdout: outputTime != null);
        using var registration = cancel.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        var errors = process.StandardError.ReadToEndAsync();
        if (outputTime != null)
        {
            const string prefix = "out_time_us=";
            while (process.StandardOutput.ReadLine() is { } line)
                if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(prefix.Length), out var us) && us >= 0)
                    outputTime(us);
        }
        process.WaitForExit();
        var stderr = errors.GetAwaiter().GetResult();
        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new FfmpegException(Tail(stderr));
    }

    public static EncoderKind DetectEncoder(string ffmpeg)
    {
        var stderr = Capture(ffmpeg, ["-hide_banner", "-encoders"]);
        var nvidia = HasGpu("NVIDIA");
        var amd = HasGpu("AMD") || HasGpu("Radeon");
        var intel = HasGpu("Intel");
        var nvenc = stderr.Contains("h264_nvenc", StringComparison.Ordinal);
        var amf = stderr.Contains("h264_amf", StringComparison.Ordinal);
        var qsv = stderr.Contains("h264_qsv", StringComparison.Ordinal);

        if (nvidia && nvenc)
            return EncoderKind.Nvenc;
        if (amd && amf)
            return EncoderKind.Amf;
        if (intel && qsv)
            return EncoderKind.Qsv;
        if (nvenc)
            return EncoderKind.Nvenc;
        if (amf)
            return EncoderKind.Amf;
        if (qsv)
            return EncoderKind.Qsv;
        return EncoderKind.None;
    }

    public static IReadOnlyList<string> Microphones(string ffmpeg)
    {
        var text = Capture(ffmpeg, ["-hide_banner", "-f", "wasapi", "-list_devices", "true", "-i", "dummy"]);
        var names = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (!line.Contains("(audio)", StringComparison.OrdinalIgnoreCase))
                continue;
            var start = line.IndexOf('"');
            var end = start >= 0 ? line.IndexOf('"', start + 1) : -1;
            if (start >= 0 && end > start)
                names.Add(line[(start + 1)..end]);
        }

        return names;
    }

    public static string VideoCodecName(EncoderKind encoder, bool av1) => encoder switch
    {
        EncoderKind.Amf => av1 ? "av1_amf" : "h264_amf",
        EncoderKind.Qsv => av1 ? "av1_qsv" : "h264_qsv",
        _ => av1 ? "av1_nvenc" : "h264_nvenc",
    };

    public static bool SupportsAv1(string ffmpeg, EncoderKind encoder)
    {
        if (encoder == EncoderKind.None)
            return false;
        var name = VideoCodecName(encoder, av1: true);
        var listed = Capture(ffmpeg, ["-hide_banner", "-encoders"]);
        if (!listed.Contains(name, StringComparison.Ordinal))
            return false;
        try
        {
            using var process = Start(ffmpeg,
            [
                "-hide_banner", "-loglevel", "error",
                "-f", "lavfi", "-i", "color=c=black:s=256x256:r=30:d=0.1",
                "-frames:v", "1",
                "-c:v", name,
                "-f", "null", "-",
            ], redirectStdout: true);
            if (!process.WaitForExit(8000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // The probe can already be gone.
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

    public static string Describe(EncoderKind encoder) => encoder switch
    {
        EncoderKind.Nvenc => "NVIDIA NVENC",
        EncoderKind.Amf => "AMD AMF",
        EncoderKind.Qsv => "Intel Quick Sync",
        _ => "no hardware encoder",
    };

    private static string Capture(string ffmpeg, IReadOnlyList<string> args)
    {
        using var process = Start(ffmpeg, args, redirectStdout: true);
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return stdout + stderr;
    }

    private static bool HasGpu(string vendor)
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (var item in searcher.Get())
            {
                var name = item["Name"]?.ToString() ?? "";
                if (name.Contains(vendor, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    public static string Tail(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "FFmpeg failed.";
        var trimmed = text.Trim();
        return trimmed.Length <= 400 ? trimmed : trimmed[^400..];
    }
}

using System.Globalization;

namespace RipClipShip.Export;

internal static class SideBars
{
    internal const int Rows = 96;

    // Measure at source width. Ignore isolated pixels but require matching edges
    // on both sides and at three different points in the clip.
    internal static int Measure(ReadOnlySpan<byte> gray, int width)
    {
        if (width < 64 || gray.Length != width * Rows) return 0;
        int left = 0, right = 0;
        for (int x = 0; x < width / 3; x++)
        {
            int a = 0, b = 0;
            for (int row = 0; row < Rows; row++)
            {
                if (gray[row * width + x] > 12) a++;
                if (gray[(row + 1) * width - 1 - x] > 12) b++;
            }
            if (a >= 3 && left == 0) left = x + 1;
            if (b >= 3 && right == 0) right = x + 1;
            if (left > 0 && right > 0)
            {
                var edge = Math.Min(left, right) - 1;
                return edge >= width / 50 && Math.Abs(left - right) <= 4 ? edge & ~1 : 0;
            }
            if (x >= 4 && (left > 0 || right > 0) && Math.Max(left, right) + 4 <= x) return 0;
        }
        return 0;
    }

    internal static int Detect(string ffmpeg, string file, ClipMetadata info, CancellationToken token)
    {
        var width = info.Width;
        if (width <= 0 || width > 8192 || info.Height <= 0 || width * 9 <= info.Height * 16 || info.Duration < 1)
            return 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var buffer = new byte[width * Rows];
            int edge = 0;
            foreach (var fraction in new[] { .15, .5, .85 })
            {
                timeout.Token.ThrowIfCancellationRequested();
                var time = (info.Duration * fraction).ToString("F3", CultureInfo.InvariantCulture);
                using var process = FfmpegRun.Start(ffmpeg, ["-v", "error", "-nostdin", "-ss", time,
                    "-i", file, "-frames:v", "1", "-vf", $"scale={width}:{Rows}:flags=area,format=gray",
                    "-f", "rawvideo", "pipe:1"], true);
                using var registration = timeout.Token.Register(() =>
                {
                    try { process.Kill(); }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                });
                var errors = process.StandardError.ReadToEndAsync();
                process.StandardOutput.BaseStream.ReadExactly(buffer);
                process.WaitForExit();
                errors.GetAwaiter().GetResult();
                var found = Measure(buffer, width);
                if (process.ExitCode != 0 || found == 0 || (edge > 0 && Math.Abs(found - edge) > 4)) return 0;
                edge = edge == 0 ? found : Math.Min(edge, found);
            }
            return edge;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or FfmpegException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }
}

using System.Diagnostics;
using System.IO;
using System.Threading;
using Xunit;
using RipClipShip.Capture;

namespace RipClipShip.Tests;

public class WindowColorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GameWindowBecomesStudioNv12AndTheFileSaysBt709(bool pipeline)
    {
        string? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Run(pipeline);
            }
            catch (Exception ex)
            {
                error = ex.ToString();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), error ?? "The capture check did not finish.");
        if (error != null)
            throw new Xunit.Sdk.XunitException(error);
    }

    private static void Run(bool pipeline)
    {
        var hwnd = OpenWhiteWindow();
        WindowCapture? capture = null;
        try
        {
            Pump(400);
            capture = WindowCapture.StartWindow(hwnd, 0, 60, pipeline);
            var frame = new byte[capture.FrameBytes];
            var best = 0;
            var until = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < until)
            {
                Pump(30);
                if (capture.CopyInto(frame))
                {
                    var max = 0;
                    var pixels = capture.Width * capture.Height;
                    for (var i = 0; i < pixels; i++)
                        if (frame[i] > max)
                            max = frame[i];
                    if (max > best)
                        best = max;
                    if (best >= 210)
                        break;
                }

                Thread.Sleep(30);
            }

            Assert.InRange(best, 210, 245);
            if (pipeline && Environment.GetEnvironmentVariable("RIPCLIPSHIP_REQUIRE_DUAL") == "1")
                Assert.True(capture.Transfers.Mode == "dual", $"{capture.Transfers.Snapshot()} {capture.Fault}");
            if (pipeline && capture.Transfers.Mode == "dual")
            {
                // Draw distinct RGB patches. Check both planes against an independent
                // single-texture capture of the same window, including padded rows.
                using var reference = WindowCapture.StartWindow(hwnd, 0, 60, false);
                var expected = new byte[reference.FrameBytes];
                Assert.Equal(expected.Length, frame.Length);
                var previous = frame[capture.Width * (capture.Height / 2) + capture.Width / 2];
                foreach (var color in new uint[] { 0x0000FF, 0x00FF00, 0xFF0000 })
                {
                    var dc = GetDC(hwnd);
                    var brush = CreateSolidBrush(color);
                    var rect = new Rect { Left = 40, Top = 30, Right = 600, Bottom = 330 };
                    try { Assert.NotEqual(0, FillRect(dc, ref rect, brush)); }
                    finally { DeleteObject(brush); ReleaseDC(hwnd, dc); }
                    var clock = Stopwatch.StartNew();
                    var center = capture.Width * (capture.Height / 2) + capture.Width / 2;
                    do
                    {
                        Pump(15);
                        capture.CopyInto(frame);
                        reference.CopyInto(expected);
                    } while ((frame[center] == previous || expected[center] != frame[center]) &&
                             clock.Elapsed < TimeSpan.FromSeconds(2));
                    Assert.NotEqual(previous, frame[center]);
                    Assert.True(frame.AsSpan().SequenceEqual(expected), "NV12 planes differ between capture paths.");
                    previous = frame[center];
                }
                Assert.True(capture.Transfers.Mode == "dual", $"{capture.Transfers.Snapshot()} {capture.Fault}");
            }

            var ffmpeg = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "third_party", "ffmpeg", "ffmpeg.exe"));
            if (!File.Exists(ffmpeg))
                ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
            Assert.True(File.Exists(ffmpeg), "ffmpeg.exe was not next to the test or in third_party.");
            var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
            if (pipeline && capture.Transfers.Mode == "dual")
                VerifyMovingFeed(hwnd, capture, ffmpeg);
            var mp4 = Path.Combine(Path.GetTempPath(), "rip-window-color.mp4");
            Encode(ffmpeg, capture, frame, mp4);
            var text = RunProbe(probe, mp4);
            Assert.Contains("color_range=tv", text);
            Assert.Contains("color_space=bt709", text);
            Assert.Contains("color_transfer=bt709", text);
            Assert.Contains("color_primaries=bt709", text);
        }
        finally
        {
            capture?.Dispose();
            DestroyWindow(hwnd);
        }
    }

    // Feed alternating patches through the real capture clock, jitter buffer,
    // backlog and NUT pipe. Read one luma sample per frame without a disk export.
    private static void VerifyMovingFeed(IntPtr hwnd, WindowCapture capture, string ffmpeg)
    {
        using var feed = new FrameFeed(capture, 60);
        using var reader = FfmpegRun.Start(ffmpeg,
            ["-v", "error", "-f", "nut", "-probesize", "3000000", "-analyzeduration", "0",
             "-i", feed.ClientPath, "-vf", "crop=2:2:100:100",
             "-fps_mode", "passthrough", "-frames:v", "60", "-f", "rawvideo", "pipe:1"], true);
        var errors = reader.StandardError.ReadToEndAsync();
        using var samples = new MemoryStream();
        var copy = reader.StandardOutput.BaseStream.CopyToAsync(samples);
        var clock = Stopwatch.StartNew();
        try
        {
            while (!reader.HasExited && clock.ElapsedMilliseconds < 7000)
            {
                var dc = GetDC(hwnd);
                var brush = CreateSolidBrush(clock.ElapsedMilliseconds / 120 % 2 == 0 ? 0x0000FFu : 0x00FF00u);
                var rect = new Rect { Left = 40, Top = 30, Right = 600, Bottom = 330 };
                try { Assert.NotEqual(0, FillRect(dc, ref rect, brush)); }
                finally { DeleteObject(brush); ReleaseDC(hwnd, dc); }
                Pump(16);
            }
            Assert.True(reader.HasExited, "Frame feed stalled.");
            Assert.True(reader.ExitCode == 0, $"FFmpeg exited {reader.ExitCode}. {errors.GetAwaiter().GetResult()}");
            copy.GetAwaiter().GetResult();
            var bytes = samples.ToArray();
            const int stride = 6; // Four Y samples and two interleaved UV bytes.
            Assert.Equal(60 * stride, bytes.Length);
            var changes = 0;
            for (var i = stride; i < bytes.Length; i += stride)
                if (Math.Abs(bytes[i] - bytes[i - stride]) > 50) changes++;
            Assert.True(changes >= 4, $"Only {changes} color transitions survived the live pipe.");
            Assert.True(capture.Transfers.Mode == "dual", $"{capture.Transfers.Snapshot()} {capture.Fault}");
            Assert.Null(capture.Fault);
        }
        finally
        {
            if (!reader.HasExited) reader.Kill();
        }
    }

    private static IntPtr OpenWhiteWindow()
    {
        _proc = DefWindowProcW;
        var brush = CreateSolidBrush(0x00FFFFFF);
        var name = "RipColorProbe" + Guid.NewGuid().ToString("N");
        var wc = new WndClass
        {
            lpfnWndProc = _proc,
            hInstance = GetModuleHandleW(null),
            hbrBackground = brush,
            lpszClassName = name,
        };
        if (RegisterClassW(ref wc) == 0)
            throw new InvalidOperationException("Could not register the color window.");
        var hwnd = CreateWindowExW(0, name, "rip", unchecked((int)0x80000000) | 0x10000000, 80, 80, 640, 360, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
            throw new InvalidOperationException("Could not open the color window.");
        SetWindowPos(hwnd, new IntPtr(-1), 80, 80, 640, 360, 0x0040);
        ShowWindow(hwnd, 5);
        UpdateWindow(hwnd);
        return hwnd;
    }

    private static void Pump(int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1))
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }

            Thread.Sleep(5);
        }
    }

    private struct Rect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    private static WndProc? _proc;

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct WndClass
    {
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int x;
        public int y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern ushort RegisterClassW(ref WndClass wc);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PeekMessageW(out Msg msg, IntPtr hwnd, uint min, uint max, uint remove);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg msg);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg msg);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    private static void Encode(string ffmpeg, WindowCapture capture, byte[] frame, string mp4)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "nv12",
            "-video_size", capture.Width + "x" + capture.Height,
            "-framerate", "30",
            "-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
            "-i", "pipe:0",
            "-c:v", "h264_nvenc", "-preset", "p4", "-tune", "ll", "-rc", "cbr",
            "-b:v", "4000k", "-maxrate", "4000k", "-bufsize", "4000k", "-profile:v", "high", "-g", "30", "-bf", "0",
            "-bsf:v", "h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=0",
            "-frames:v", "8",
            mp4,
        };
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
        var stderr = process.StandardError.ReadToEndAsync();
        for (var i = 0; i < 8; i++)
            process.StandardInput.BaseStream.Write(frame, 0, frame.Length);
        process.StandardInput.Close();
        Assert.True(process.WaitForExit(15000), "ffmpeg did not finish the color clip.");
        var error = stderr.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, error);
    }

    private static string RunProbe(string probe, string mp4)
    {
        var start = new ProcessStartInfo(probe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-hide_banner");
        start.ArgumentList.Add("-show_streams");
        start.ArgumentList.Add(mp4);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffprobe did not start.");
        var text = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit(10000);
        return text;
    }
}

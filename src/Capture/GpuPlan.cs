using RipClipShip.Native;
using Vortice.DXGI;
using Vortice.Direct3D11;
using Windows.Graphics.Capture;
using System.Runtime.InteropServices;

namespace RipClipShip.Capture;

internal readonly record struct GpuPlan(int QueueFrames, long BudgetBytes)
{
    // Use the actual capture adapter's local DXGI budget. It is already adjusted
    // for competing clients. Never reserve the entire budget or force residency.
    internal static GpuPlan Choose(int width, int height, int fps, long budget, long usage, long freeRam)
    {
        if (width is < 64 or > 4096 || height is < 64 or > 4096 ||
            fps is not (30 or 60 or 120) || usage < 0 || budget <= usage)
            return default;
        long headroom = budget - usage;
        // Leave more space for the game on a system with abundant RAM.
        long reserve = freeRam is > 0 and < (4L << 30) ? 512L << 20 : 1024L << 20;
        long allowance = Math.Min(headroom / 3, headroom - reserve);
        long texture = (long)((width + 255) & ~255) * ((height + 31) & ~31) * 3 / 2;
        int delay = Math.Clamp(fps * WindowCapture.JitterMilliseconds / 1000, 3, 30);
        // Include encoder surfaces and the producer and consumer's active frames.
        long remaining = allowance - (128L << 20) - (delay + 12L) * texture;
        if (remaining < texture * Math.Max(4, fps / 5)) return default;
        return new((int)Math.Min(fps / 2, remaining / texture), headroom);
    }
}

public sealed partial class WindowCapture
{
    private bool _directWaiting;

    internal DirectEncoder? TryDirect(string ffmpeg, int bits, bool av1, out GpuPlan plan)
    {
        plan = default;
        if (UsesDisplay || _readbacks != null || _device == null) return null;
        var dir = Path.GetDirectoryName(Path.GetFullPath(ffmpeg))!;
        if (!File.Exists(Path.Combine(dir, "avcodec-62.dll")) ||
            !File.Exists(Path.Combine(dir, "avutil-60.dll"))) return null;
        using var dxgi = _device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgi.GetAdapter();
        if (adapter.Description.VendorId != 0x10de) return null;
        using var local = adapter.QueryInterface<IDXGIAdapter3>();
        var v = local.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local);
        plan = GpuPlan.Choose(Width, Height, _fps, (long)v.Budget, (long)v.CurrentUsage, FrameBacklog.AvailableMemory());
        if (plan.QueueFrames == 0) return null;
        var encoder = new DirectEncoder(_device, Width, Height, _fps, bits, dir, av1);
        Transfers.Mode = $"direct NVENC {(av1 ? "AV1" : "H.264")}, up to {plan.QueueFrames} queued frames, {plan.BudgetBytes >> 20} MiB initial GPU headroom";
        return encoder;
    }

    // In direct mode the raw pump is idle. Consume the newest lease on the
    // sampling thread. Never hold the arrival lock while calling the driver.
    internal nint SampleGpu(DirectEncoder encoder)
    {
        Direct3D11CaptureFrame? frame;
        lock (_gate)
        {
            if (_pending == null && !_stop && !NeedsRestart)
            {
                _directWaiting = true;
                try
                {
                    // A WGC frame can arrive just after the sampling deadline.
                    // Use part of the existing audio/video cushion to absorb
                    // scheduling jitter while keeping the frame clock intact.
                    var graceMs = Math.Clamp(250 / _fps, 2, 6);
                    var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * graceMs / 1000;
                    do
                    {
                        var remaining = deadline - Stopwatch.GetTimestamp();
                        if (remaining <= 0 || _stop || NeedsRestart)
                            break;
                        var wait = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond,
                            remaining * TimeSpan.TicksPerSecond / Stopwatch.Frequency));
                        Monitor.Wait(_gate, wait);
                    }
                    while (_pending == null);
                }
                finally { _directWaiting = false; }
            }
            if (_stop || NeedsRestart) return 0;
            frame = _pending;
            _pending = null;
        }
        if (frame == null) return 0;
        using var lease = frame;
        if (frame.ContentSize.Width != _inputWidth || frame.ContentSize.Height != _inputHeight)
        {
            if (!User32.IsIconic(_hwnd) && frame.ContentSize.Width >= 64 && frame.ContentSize.Height >= 64)
                Volatile.Write(ref _needsRestart, 1);
            return 0;
        }
        using var texture = OpenTexture(frame.Surface);
        ConvertTexture(texture);
        if ((!WindowInFront() || User32.IsIconic(_hwnd)) && CoveredFrameIsBlack()) return 0;
        return encoder.Copy(_context!, _output!);
    }

    private bool CoveredFrameIsBlack()
    {
        _context!.CopyResource(_staging!, _output);
        _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out MappedSubresource mapped).CheckError();
        try
        {
            if (mapped.DataPointer == IntPtr.Zero || mapped.RowPitch < Width)
                throw new InvalidOperationException("Incomplete GPU surface.");
            int dx = Math.Max(1, Width / 8), dy = Math.Max(1, Height / 6);
            for (int y = dy / 2; y < Height; y += dy)
                for (int x = dx / 2; x < Width; x += dx)
                    if (Marshal.ReadByte(mapped.DataPointer, (int)mapped.RowPitch * y + x) > 20)
                        return false;
            return true;
        }
        finally { _context.Unmap(_staging!, 0); }
    }
}

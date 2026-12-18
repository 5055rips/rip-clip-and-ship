using System.Threading;
using System.Windows.Forms;
using RipClipShip.Capture;
using RipClipShip.Native;
using Xunit;

namespace RipClipShip.Tests;

public class DisplayCaptureTests
{
    [Fact]
    public void FullscreenMonitorProducesAFrame()
    {
        Exception? last = null;
        var tried = 0;
        foreach (var screen in Screen.AllScreens)
        {
            var monitor = User32.MonitorFromPoint(
                new User32.Point { X = screen.Bounds.Left + 1, Y = screen.Bounds.Top + 1 },
                User32.MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero)
                continue;
            tried++;
            WindowCapture? capture = null;
            try
            {
                capture = WindowCapture.StartDisplay(monitor, 0);
                Assert.True(capture.UsesDisplay);
                var frame = new byte[capture.FrameBytes];
                var until = DateTime.UtcNow.AddSeconds(2);
                while (DateTime.UtcNow < until)
                {
                    if (capture.CopyInto(frame))
                    {
                        Assert.True(capture.Width >= 64 && capture.Height >= 64);
                        Assert.Equal(0, capture.Width % 2);
                        Assert.Equal(0, capture.Height % 2);
                        return;
                    }

                    Thread.Sleep(30);
                }

                last = new Xunit.Sdk.XunitException("No frame arrived. " + capture.Fault);
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                last = ex;
            }
            finally
            {
                capture?.Dispose();
            }
        }

        Assert.True(tried > 0, "No monitor was available.");
        throw last ?? new Xunit.Sdk.XunitException("Display capture produced no frame.");
    }
}

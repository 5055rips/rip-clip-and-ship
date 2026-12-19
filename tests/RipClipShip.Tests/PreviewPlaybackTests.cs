using System.Diagnostics;
using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using RipClipShip.Capture;
using RipClipShip.Ui;
using Xunit;

namespace RipClipShip.Tests;

public class PreviewPlaybackTests
{
    [Fact]
    public void ChangedMixCopiesTheProxyPictureButUsesOriginalAudio()
    {
        var subset = CaptureArguments.RemixPreview("master.mp4", "proxy.mp4", "out.mp4", [0, 2]);
        Assert.Contains("0:v:0", subset);
        Assert.Contains("[1:a:0][1:a:2]amix=inputs=2:duration=longest:normalize=0[a]", subset);
        Assert.Contains("copy", subset);
        var direct = CaptureArguments.RemixPreview("master.mp4", "master.mp4", "out.mp4", [1]);
        Assert.Single(direct, arg => arg == "-i");
        Assert.Contains("0:a:1", direct);
    }

    [NvencFact]
    public async Task FirstPlayHonorsThePausedScrubOnAMixedPreview()
    {
        var temp = Directory.CreateTempSubdirectory("rip-playback-");
        try
        {
            var ffmpeg = NvencFactAttribute.Ffmpeg;
            var master = Path.Combine(temp.FullName, "master.mp4");
            var preview = Path.Combine(temp.FullName, "preview.mp4");
            FfmpegRun.Run(ffmpeg, [
                "-v", "error", "-nostdin", "-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=9",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=9",
                "-map", "0:v", "-map", "1:a", "-map", "1:a",
                "-c:v", "h264_nvenc", "-g", "30", "-c:a", "aac", master
            ]);
            FfmpegRun.Run(ffmpeg, CaptureArguments.PreviewMix(master, preview, 2));
            var single = Path.Combine(temp.FullName, "single.mp4");
            FfmpegRun.Run(ffmpeg, CaptureArguments.RemixPreview(master, preview, single, [1]));

            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { CheckPlayback(single); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static void CheckPlayback(string path)
    {
        var player = new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual,
            IsMuted = true, Volume = 0, ScrubbingEnabled = true,
        };
        try
        {
            var opened = false;
            player.MediaOpened += (_, _) => opened = true;
            player.Source = new Uri(path);
            player.Pause();
            WaitFor(() => opened, 8000);
            Assert.True(player.HasAudio);
            player.Position = TimeSpan.FromSeconds(6);
            WaitFor(() => Math.Abs(player.Position.TotalSeconds - 6) < 0.1, 3000);
            EditorWindow.StartPlayback(player, 6);
            Assert.Equal(1d, player.Volume);
            // Do not accept the value just assigned to Position as playback.
            // A reset to zero cannot naturally reach six seconds in two seconds.
            WaitFor(() => player.Position.TotalSeconds > 6.25, 2000);
        }
        finally
        {
            player.Close();
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }
    }

    private static void WaitFor(Func<bool> ready, int milliseconds)
    {
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) => frame.Continue = !ready() && elapsed.ElapsedMilliseconds < milliseconds;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.True(ready(), "Timed out waiting for WPF playback.");
    }
}

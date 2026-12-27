using System.Windows;
using System.Windows.Controls;

namespace RipClipShip.Ui;

public partial class SettingsWindow
{
    internal Func<string>? LiveReport { get; set; }

    private string DiagnosticsHeader() => string.Join(Environment.NewLine,
        $"Rip Clip & Ship {StackInfo.Version} | Windows build {Environment.OSVersion.Version.Build}",
        ObsPortable.Status.Message,
        $"Saved preference: {(Settings.UseObs ? "OBS Game Capture" : "Window Capture")}");

    private static string DisplayAdapters()
    {
        try
        {
            using var query = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            query.Options.Timeout = TimeSpan.FromSeconds(3);
            using var results = query.Get();
            var names = new List<string>();
            foreach (System.Management.ManagementBaseObject adapter in results)
            {
                using (adapter)
                    if (adapter["Name"] is string name && name.Length is > 0 and < 100 &&
                        !name.Any(char.IsControl) && name.IndexOfAny(['/', '\\', ':']) < 0)
                        names.Add(name);
            }
            if (names.Count > 0) return "Display adapters: " + string.Join(", ", names.Take(4));
        }
        catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
        return "Display adapters unavailable";
    }

    private string _lastReport = "";
    private int _copyAttempt;

    private void ShowReport(object sender, RoutedEventArgs e)
    {
        var dialog = new AppDialog(this, "Recording diagnostics", _lastReport);
        dialog.Dismiss.Content = "Close";
        EnableReportCopy(dialog, _lastReport);
        dialog.ShowDialog();
    }

    private static void EnableReportCopy(AppDialog dialog, string report)
    {
        dialog.Dismiss.ClearValue(StyleProperty);
        dialog.CopyAction.Visibility = Visibility.Visible;
        dialog.CopyAction.Width = double.NaN;
        dialog.CopyAction.MinWidth = 124;
        dialog.CopyAction.Click += (_, _) =>
            dialog.CopyAction.Content = CopyReport(report) ? "✓ Copied to clipboard" : "Clipboard busy. Try again";
    }

    private async void OnCopyCapture(object sender, RoutedEventArgs e) =>
        await CopyDiagnosticsAsync(CopyReport);

    private async Task CopyDiagnosticsAsync(Func<string, bool> writeClipboard)
    {
        var attempt = ++_copyAttempt;
        CopyDiagnostics.IsEnabled = false;
        ViewReport.Visibility = Visibility.Collapsed;
        CopyStatus.Foreground = System.Windows.Media.Brushes.Silver;
        CopyStatus.Text = "Preparing report…";
        var copied = false;
        try
        {
            var folder = Settings.SaveFolder;
            var status = LiveReport?.Invoke() ?? "Idle";
            var header = DiagnosticsHeader();
            var report = await Task.Run(() =>
            {
                var latest = AppHost.SavedClips(folder).FirstOrDefault();
                var details = latest == null ? "No recordings in the save folder." :
                    ClipHealth.Describe(LibraryClip.Read(latest), _ffmpeg, false, CancellationToken.None);
                return $"{header}\n{DisplayAdapters()}\n\nCurrent session\n{status}\n\nLatest recording\n{details}";
            });
            if (_closed || !IsVisible) return;
            _lastReport = report;
            ViewReport.Visibility = Visibility.Visible;
            copied = writeClipboard(report);
            CopyStatus.Foreground = copied ? System.Windows.Media.Brushes.LightGreen : System.Windows.Media.Brushes.SandyBrown;
            CopyStatus.Text = copied ? "✓ Copied to clipboard. Press Ctrl\u2060+\u2060V to paste."
                                     : "Clipboard busy. Click Copy diagnostics to retry.";
        }
        catch (Exception)
        {
            if (_closed) return;
            CopyStatus.Foreground = System.Windows.Media.Brushes.SandyBrown;
            CopyStatus.Text = "Couldn’t prepare the report. Check the save folder and try again.";
        }
        finally
        {
            CopyDiagnostics.IsEnabled = true;
        }
        if (!copied) return;
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (!_closed && attempt == _copyAttempt) CopyStatus.Text = "";
    }

    private static bool CopyReport(string report)
    {
        try { System.Windows.Clipboard.SetText(report); return true; }
        catch (System.Runtime.InteropServices.ExternalException) { return false; }
    }

    private void AnalyzeSelection(object sender, RoutedEventArgs e)
    {
        var clip = _filtered.FirstOrDefault(c => _selected.Contains(c.Key));
        if (clip == null || _selected.Count != 1) return;
        AnalyzeClip(this, clip, _ffmpeg, DiagnosticsHeader());
    }

    internal static void AnalyzeClip(Window owner, LibraryClip clip, string ffmpeg, string header)
    {
        using var stop = new CancellationTokenSource();
        var dialog = new AppDialog(owner, "Recording health", "Checking for pauses and audio timing. This can take a while for longer clips.");
        dialog.Dismiss.Content = "Cancel";
        dialog.Closed += (_, _) => stop.Cancel();
        dialog.Loaded += async (_, _) =>
        {
            var token = stop.Token;
            try
            {
                var report = await Task.Run(() =>
                    $"{header}\n{DisplayAdapters()}\n\nSelected clip\n{ClipHealth.Describe(clip, ffmpeg, true, token)}", token);
                if (token.IsCancellationRequested) return;
                dialog.Message.Text = report;
                EnableReportCopy(dialog, report);
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!token.IsCancellationRequested)
                    dialog.Message.Text = "Could not read this clip. Reopen Clips and try again.";
            }
            finally { if (!token.IsCancellationRequested) dialog.Dismiss.Content = "Close"; }
        };
        dialog.ShowDialog();
    }
}

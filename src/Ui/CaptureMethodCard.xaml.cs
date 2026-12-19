using System.Windows;

namespace RipClipShip.Ui;

public partial class CaptureMethodCard : System.Windows.Controls.UserControl
{
    private CancellationTokenSource? _install;

    internal event Action<bool>? InstallingChanged;
    internal bool IsInstalling => _install != null;

    internal bool UseObs
    {
        get => GameOption.IsChecked == true;
        set => (value ? GameOption : WindowOption).IsChecked = true;
    }

    public CaptureMethodCard()
    {
        InitializeComponent();
        PackageInfo.Text = $"OBS {ObsPortable.Version} · {ObsPortable.ZipBytes / 1_000_000d:N0} MB";
    }

    private void OnMethodChanged(object sender, RoutedEventArgs e)
    {
        var windows10 = AppSettings.IsWindows10(Environment.OSVersion.Version);
        PortablePanel.Visibility = UseObs ? Visibility.Visible : Visibility.Collapsed;
        if (!UseObs)
        {
            Description.Text = windows10
                ? "Windows 10 shows a yellow border around the game window while recording. The border stays out of your clips."
                : "Windows records only the selected game window. No download needed. If you see a yellow border, open Settings > Advanced.";
            return;
        }

        Description.Text = (windows10
            ? "Game Capture avoids the yellow border. If OBS cannot capture the game directly, Window Capture will record it with a yellow border."
            : "OBS records the selected game in the background. If Game Capture cannot start, OBS tries Window Capture.");
        UpdateInstallState();
    }

    private void UpdateInstallState()
    {
        var ready = !IsInstalling && ObsPortable.IsInstalled;
        InstallRow.Visibility = !ready && !IsInstalling ? Visibility.Visible : Visibility.Collapsed;
        ProgressRow.Visibility = IsInstalling ? Visibility.Visible : Visibility.Collapsed;
        InstallHint.Visibility = Fallback.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        ReadyText.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        ReadyText.Text = $"Portable OBS {ObsPortable.Version} is ready.";
        ErrorText.Visibility = !ready && ErrorText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Methods.IsEnabled = !IsInstalling;
    }

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (!UseObs || IsInstalling)
            return;

        using var cancel = new CancellationTokenSource();
        _install = cancel;
        CancelButton.IsEnabled = true;
        ErrorText.Text = "";
        ProgressBar.Value = 0;
        ProgressText.Text = "Starting download...";
        UpdateInstallState();
        InstallingChanged?.Invoke(true);
        var progress = new Progress<(double Fraction, string Status)>(step =>
        {
            // Reports posted to the dispatcher can outlive a canceled attempt.
            if (_install != cancel || cancel.IsCancellationRequested)
                return;
            ProgressBar.Value = Math.Clamp(step.Fraction, 0, 1);
            ProgressText.Text = step.Status;
        });

        try
        {
            await ObsPortable.InstallAsync(progress, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            InstallButton.Content = "Retry install";
        }
        catch (Exception ex)
        {
            InstallButton.Content = "Retry install";
            ErrorText.Text = $"Could not install portable OBS. {ex.Message}";
        }
        finally
        {
            _install = null;
            UpdateInstallState();
            InstallingChanged?.Invoke(false);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => CancelInstall();

    internal void CancelInstall()
    {
        if (_install == null)
            return;
        CancelButton.IsEnabled = false;
        ProgressText.Text = "Canceling...";
        _install.Cancel();
    }
}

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

    public CaptureMethodCard() : this(AppSettings.IsWindows10(Environment.OSVersion.Version)) { }

    internal CaptureMethodCard(bool windows10)
    {
        InitializeComponent();
        if (windows10)
        {
            Methods.Children.Remove(GameOption);
            Methods.Children.Insert(0, GameOption);
        }

        var recommended = windows10 ? GameOption : WindowOption;
        System.Windows.Automation.AutomationProperties.SetItemStatus(recommended, "Recommended");
        WindowOption.Tag = windows10
            ? "No extra download. A yellow border appears while recording."
            : "Records your game window using built-in Windows capture. No extra download required.";
        GameOption.Tag = windows10
            ? "Avoids the Windows 10 yellow border by capturing gameplay directly. Requires a portable OBS download."
            : "Captures gameplay directly through OBS. Requires a portable OBS download.";
        GameOption.ToolTip = "If OBS Game Capture cannot start, OBS tries Window Capture instead.";
        WindowOption.ToolTip = windows10 ? "The border stays out of your clips." :
            "For help with a yellow border, open Recording in Settings.";
        // Setup and Settings apply the saved choice after construction.
        UseObs = windows10;
        PackageInfo.Text = $"OBS {ObsPortable.Version} · {ObsPortable.ZipBytes / 1_000_000d:N0} MB";
    }

    private void OnMethodChanged(object sender, RoutedEventArgs e)
    {
        UpdateInstallState();
    }

    private void UpdateInstallState()
    {
        PortablePanel.Visibility = UseObs ? Visibility.Visible : Visibility.Collapsed;
        Methods.IsEnabled = !IsInstalling;
        if (!UseObs) return;
        ShowInstallStatus(ObsPortable.Status);
    }

    internal void ShowInstallStatus(PortableStatus status)
    {
        var ready = status.State == PortableState.Current;
        StatusRow.Visibility = IsInstalling ? Visibility.Collapsed : Visibility.Visible;
        InstallStatus.Text = status.Message;
        InstallButton.Content = status.Action;
        InstallDot.Fill = status.State switch
        {
            PortableState.Current => Brushes.MediumSeaGreen,
            PortableState.Outdated => Brushes.Orange,
            PortableState.Damaged => Brushes.Salmon,
            _ => Brushes.Silver
        };
        InstallRow.Visibility = !ready && !IsInstalling ? Visibility.Visible : Visibility.Collapsed;
        ProgressRow.Visibility = IsInstalling ? Visibility.Visible : Visibility.Collapsed;
        InstallHint.Visibility = Fallback.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        ErrorText.Visibility = !ready && ErrorText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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
            ErrorText.Text = "Download canceled. You can try again.";
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"Portable OBS setup failed. {ex.Message}";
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

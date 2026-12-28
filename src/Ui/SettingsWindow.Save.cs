using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace RipClipShip.Ui;

public partial class SettingsWindow
{
    internal Action<AppSettings>? ApplySettings { get; set; }
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private string? _baseline;

    // Compare only editable controls. Library filters, update state and clip selection
    // must not count as edits or overwrite a pending settings change.
    private string Snapshot() => System.Text.Json.JsonSerializer.Serialize(new object?[]
    {
        ReducedPreviewBox.IsChecked, AutoOpenBox.IsChecked, StartupBox.IsChecked, StartMinimizedBox.IsChecked, CaptureMethod.UseObs, _resolution, _frameRate, _quality, _codec,
        BufferBox.Text, ReplayGrace.SelectedValue, SaveFolderBox.Text, GameVolumeBox.Value, MicBox.IsChecked, MicMuteBox.IsChecked,
        MicDeviceBox.SelectedItem, MicVolumeBox.Value, DiscordTrackBox.IsChecked, DiscordMuteBox.IsChecked,
        DiscordVolumeBox.Value, DeathBox.IsChecked, PostRollBox.Text, LogBox.Text, _games,
        _committedHotkey, DiscordBox.Text, KeepExports.IsChecked, SizeRule.IsChecked,
        Limit.Text, AgeRule.IsChecked, Days.Text
    });

    private bool Dirty => _baseline != null && Snapshot() != _baseline;

    private void TrackChanges()
    {
        foreach (var input in new[] { BufferBox, SaveFolderBox, PostRollBox, LogBox, DiscordBox, Limit, Days })
            input.TextChanged += (_, _) => RefreshSaveState();
        foreach (var toggle in new[] { ReducedPreviewBox, AutoOpenBox, StartupBox, StartMinimizedBox, MicBox, MicMuteBox, DiscordTrackBox,
                     DiscordMuteBox, DeathBox, KeepExports, SizeRule, AgeRule })
        {
            toggle.Checked += (_, _) => RefreshSaveState();
            toggle.Unchecked += (_, _) => RefreshSaveState();
        }
        foreach (var volume in new[] { GameVolumeBox, MicVolumeBox, DiscordVolumeBox })
            volume.ValueChanged += (_, _) => RefreshSaveState();
        ReplayGrace.SelectionChanged += (_, _) => RefreshSaveState();
        MicDeviceBox.SelectionChanged += (_, _) => RefreshSaveState();
        CaptureMethod.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => RefreshSaveState()));
        _noticeTimer.Tick += (_, _) => HideNotice();
        Closed += (_, _) => _noticeTimer.Stop();
        Closing += (_, e) =>
        {
            if (e.Cancel || !Dirty) return;
            var choice = AskToSave();
            e.Cancel = choice == null || (choice == true && !SaveChanges());
        };
        _baseline = Snapshot();
        RefreshSaveState();
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        SavedNotice.Visibility = Visibility.Collapsed;
    }

    private void RefreshSaveState()
    {
        if (_baseline == null) return;
        HideNotice();
        Validation.Text = "";
        SaveButton.IsEnabled = !CaptureMethod.IsInstalling && Dirty;
    }

    private void MarkSaved()
    {
        _baseline = Snapshot();
        RefreshSaveState();
        SavedNotice.Visibility = Visibility.Visible;
        _noticeTimer.Start();
    }

    private bool? AskToSave()
    {
        var dialog = new ToolWindow
        {
            Title = "Unsaved changes", Owner = this, ShowInTaskbar = false,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var content = new StackPanel { Margin = new Thickness(22), MinWidth = 375 };
        content.Children.Add(new TextBlock { Text = "Save changes before closing?", FontSize = 18,
            FontWeight = FontWeights.SemiBold });
        var actions = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        bool? choice = null;
        void Add(string label, bool? value)
        {
            var button = new Button { Content = label, MinWidth = 94, Height = 40,
                Margin = new Thickness(8, 0, 0, 0), IsCancel = value == null };
            if (value == true)
            {
                button.Style = (Style)FindResource("PrimaryButton");
                button.IsEnabled = !CaptureMethod.IsInstalling;
            }
            button.Click += (_, _) => { choice = value; dialog.Close(); };
            actions.Children.Add(button);
        }
        Add("Cancel", null);
        Add("Discard", false);
        Add("Save", true);
        content.Children.Add(actions);
        dialog.Content = content;
        dialog.ShowDialog();
        return choice;
    }
}

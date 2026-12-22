using System.Windows;

namespace RipClipShip.Ui;

internal partial class AppDialog : ToolWindow
{
    internal AppDialog(Window owner, string heading, string message)
    {
        InitializeComponent();
        Owner = owner;
        Heading.Text = heading;
        Message.Text = message;
        Loaded += (_, _) => Dismiss.Focus();
    }

    internal static void ShowMessage(Window owner, string message, string heading) =>
        new AppDialog(owner, heading, message).ShowDialog();

    internal static bool AskDelete(Window owner, LibraryClip[] clips, int protectedCount)
    {
        if (clips.Length == 0 || clips.Any(c => c.Label.Protected)) return false;
        var size = ClipStorage.DisplaySize(clips.Sum(c => c.Bytes));
        var heading = clips.Length == 1 ? "Delete this clip?" : $"Delete {clips.Length} clips?";
        var message = clips.Length == 1
            ? $"This clip ({size}) will move to the Recycle Bin."
            : $"These clips ({size}) will move to the Recycle Bin.";
        if (protectedCount > 0)
            message += protectedCount == 1 ? "\n1 protected clip will stay in your library."
                : $"\n{protectedCount} protected clips will stay in your library.";

        var dialog = new AppDialog(owner, heading, message);
        dialog.Names.Text = string.Join(Environment.NewLine, clips.Select(c => Path.GetFileName(c.Path)));
        dialog.FileList.Visibility = dialog.DeleteAction.Visibility = Visibility.Visible;
        dialog.Dismiss.Content = "Cancel";
        dialog.Dismiss.ClearValue(StyleProperty);
        dialog.Dismiss.IsDefault = true;
        return dialog.ShowDialog() == true;
    }

    private void ConfirmDelete(object sender, RoutedEventArgs e) => DialogResult = true;
}

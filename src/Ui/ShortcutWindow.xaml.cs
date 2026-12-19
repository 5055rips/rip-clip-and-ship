using System.Windows;

namespace RipClipShip.Ui;

public partial class ShortcutWindow : ToolWindow
{
    public ShortcutWindow() => InitializeComponent();

    private void OnCreate(object sender, RoutedEventArgs e) => DialogResult = true;
}

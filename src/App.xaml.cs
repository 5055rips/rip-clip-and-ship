using System.Windows;

namespace RipClipShip;

public partial class App : Application
{
    private AppHost? _host;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        InstallFolder.RemoveRuntimeDump();
        _host = new AppHost();
        if (!_host.Start())
        {
            _host.Dispose();
            _host = null;
            Shutdown();
        }
    }

    private void OnExit(object sender, ExitEventArgs e)
    {
        _host?.Dispose();
        _host = null;
    }
}

using System.Threading;
using Wpf = System.Windows;

namespace OpenSMB.UI;

public partial class App : Wpf.Application
{
    private static Mutex? _singleInstanceMutex;

    protected override void OnStartup(Wpf.StartupEventArgs e)
    {
        _singleInstanceMutex = new Mutex(true, "Global\\OpenSMB.UI.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Wpf.MessageBox.Show(
                "OpenSMB Dashboard is already running (check your System Tray near the clock).",
                "OpenSMB",
                Wpf.MessageBoxButton.OK,
                Wpf.MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
    }

    protected override void OnExit(Wpf.ExitEventArgs e)
    {
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}

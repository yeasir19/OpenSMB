using System.Threading;
using Wpf = System.Windows;

namespace OpenSMB.UI;

public partial class App : Wpf.Application
{
    private const string MutexName = "Global\\OpenSMB.UI.SingleInstance";
    private const string ShowEventName = "Global\\OpenSMB.UI.ShowWindow";

    private static Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _listenerCts;

    public static bool StartMinimized { get; private set; }

    protected override void OnStartup(Wpf.StartupEventArgs e)
    {
        StartMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            if (!StartMinimized)
            {
                try
                {
                    using var existingEvent = EventWaitHandle.OpenExisting(ShowEventName);
                    existingEvent.Set();
                }
                catch
                {
                    Wpf.MessageBox.Show(
                        "OpenSMB Dashboard is already running (check your System Tray near the clock).",
                        "OpenSMB",
                        Wpf.MessageBoxButton.OK,
                        Wpf.MessageBoxImage.Information);
                }
            }

            Shutdown();
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _listenerCts = new CancellationTokenSource();
        var token = _listenerCts.Token;

        var listenerThread = new Thread(() =>
        {
            var handles = new[] { _showWindowEvent, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                int signaled = WaitHandle.WaitAny(handles);
                if (signaled != 0) break;

                Dispatcher.Invoke(() =>
                {
                    if (MainWindow is MainWindow mw)
                    {
                        mw.RestoreFromTray();
                    }
                });
            }
        })
        {
            IsBackground = true,
            Name = "OpenSMB.UI.ShowWindowListener"
        };
        listenerThread.Start();

        base.OnStartup(e);
    }

    protected override void OnExit(Wpf.ExitEventArgs e)
    {
        _listenerCts?.Cancel();
        _showWindowEvent?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}

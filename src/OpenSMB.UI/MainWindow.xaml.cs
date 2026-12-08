using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OpenSMB.Core.Ipc;
using OpenSMB.Core.Models;
using OpenSMB.UI.Services;
using Wpf = System.Windows;
using WinForms = System.Windows.Forms;

namespace OpenSMB.UI;

public partial class MainWindow : Window
{
    private readonly PipeControlClient _pipe = new();
    private readonly DispatcherTimer _pollTimer;

    private WinForms.NotifyIcon? _trayIcon;
    private bool _allowExit;
    private bool _trayHintShown;

    private AppConfig _config = new();
    private bool _isServerRunning;
    private string _hostLanIp = "127.0.0.1";

    private readonly ObservableCollection<ActiveSessionDto> _sessions = new();
    private readonly ObservableCollection<ShareConfig> _shares = new();
    private readonly ObservableCollection<UserConfig> _users = new();

    public MainWindow()
    {
        InitializeComponent();

        SessionsGrid.ItemsSource = _sessions;
        SharesGrid.ItemsSource = _shares;
        UsersGrid.ItemsSource = _users;

        _hostLanIp = DetectPrimaryLanIp();
        InitializeSystemTray();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pollTimer.Tick += async (_, _) => await RefreshStatusAsync();

        Loaded += async (_, _) =>
        {
            await LoadConfigAsync();
            await RefreshStatusAsync();
            UpdateQuickAccessText();
            _pollTimer.Start();
        };

        Closing += MainWindow_Closing;
    }

    private void InitializeSystemTray()
    {
        Icon? appIcon = null;
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "OpenSMB.ico");
        if (File.Exists(icoPath))
        {
            appIcon = new Icon(icoPath);
        }
        else if (!string.IsNullOrEmpty(Environment.ProcessPath))
        {
            appIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        }

        _trayIcon = new WinForms.NotifyIcon
        {
            Icon = appIcon ?? SystemIcons.Application,
            Text = "OpenSMB — Unlimited Local SMB2/3 Server",
            Visible = true
        };

        var menu = new WinForms.ContextMenuStrip();
        var openItem = new WinForms.ToolStripMenuItem("Open OpenSMB Dashboard") { Font = new Font("Segoe UI", 9f, System.Drawing.FontStyle.Bold) };
        openItem.Click += (_, _) => RestoreFromTray();

        var toggleServerItem = new WinForms.ToolStripMenuItem("Start / Stop Server");
        toggleServerItem.Click += async (_, _) => await Dispatcher.InvokeAsync(async () =>
        {
            var cmd = _isServerRunning ? PipeCommands.StopServer : PipeCommands.StartServer;
            await _pipe.SendCommandAsync(cmd);
            await RefreshStatusAsync();
        });

        var copyIpItem = new WinForms.ToolStripMenuItem($"Copy LAN IP ({_hostLanIp})");
        copyIpItem.Click += (_, _) => Dispatcher.Invoke(() => Wpf.Clipboard.SetText(_hostLanIp));

        var exitItem = new WinForms.ToolStripMenuItem("Exit Dashboard");
        exitItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            _allowExit = true;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            Close();
        });

        menu.Items.Add(openItem);
        menu.Items.Add(toggleServerItem);
        menu.Items.Add(copyIpItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
        });
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowExit)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown && _trayIcon is not null)
            {
                _trayHintShown = true;
                _trayIcon.ShowBalloonTip(
                    2500,
                    "OpenSMB is still running",
                    "Minimized to System Tray. Double-click the OpenSMB icon anytime to reopen.",
                    WinForms.ToolTipIcon.Info);
            }
        }
        else
        {
            _pollTimer.Stop();
            _trayIcon?.Dispose();
        }
    }

    private static string DetectPrimaryLanIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(addr.Address))
                    {
                        var ip = addr.Address.ToString();
                        if (!ip.StartsWith("169.254."))
                            return ip;
                    }
                }
            }
        }
        catch { }

        return "127.0.0.1";
    }

    private void UpdateQuickAccessText()
    {
        var firstShare = _shares.FirstOrDefault(s => s.IsEnabled)?.Name ?? "Public";
        HostLanBannerText.Text = $@"\\{_hostLanIp}\{firstShare}";
        ClientGuideText.Text =
            $"File Explorer Address Bar:\n  \\\\{_hostLanIp}\\{firstShare}\n\n" +
            $"Map Network Drive (CMD / PowerShell):\n  net use Z: \\\\{_hostLanIp}\\{firstShare} /user:admin <password> /persistent:yes";
    }

    // --- Navigation ---
    private void ShowPage(UIElement activePage, Wpf.Controls.Button activeBtn)
    {
        PageDashboard.Visibility = Visibility.Collapsed;
        PageShares.Visibility = Visibility.Collapsed;
        PageUsers.Visibility = Visibility.Collapsed;
        PageTools.Visibility = Visibility.Collapsed;
        activePage.Visibility = Visibility.Visible;

        var transparent = System.Windows.Media.Brushes.Transparent;
        var muted = (SolidColorBrush)FindResource("TextSecondary");
        var activeBg = (SolidColorBrush)FindResource("SurfaceDark");

        foreach (var btn in new[] { NavDashboardBtn, NavSharesBtn, NavUsersBtn, NavToolsBtn })
        {
            btn.Background = transparent;
            btn.Foreground = muted;
        }

        activeBtn.Background = activeBg;
        activeBtn.Foreground = System.Windows.Media.Brushes.White;
    }

    private void NavDashboardBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageDashboard, NavDashboardBtn);
    private void NavSharesBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageShares, NavSharesBtn);
    private void NavUsersBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageUsers, NavUsersBtn);
    private void NavToolsBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageTools, NavToolsBtn);

    // --- IPC Data ---
    private async Task LoadConfigAsync()
    {
        var (ok, cfg, msg) = await _pipe.GetConfigAsync();
        if (!ok || cfg is null)
        {
            FooterLogText.Text = msg;
            return;
        }

        _config = cfg;
        _shares.Clear();
        foreach (var s in _config.Shares) _shares.Add(s);

        _users.Clear();
        foreach (var u in _config.Users) _users.Add(u);

        UpdateQuickAccessText();
    }

    private async Task RefreshStatusAsync()
    {
        var (ok, status, msg) = await _pipe.GetStatusAsync();
        if (!ok || status is null)
        {
            _isServerRunning = false;
            SetStatusIndicator("SERVICE OFFLINE", "#EF4444", "#FCA5A5");
            StartStopBtn.Content = "Start Server";
            KpiPort445.Text = "Service offline";
            ToolsPortDetailText.Text = msg;
            FooterLogText.Text = msg;
            return;
        }

        _isServerRunning = status.IsRunning;
        if (_isServerRunning)
        {
            SetStatusIndicator($"RUNNING :{status.Port}", "#10B981", "#6EE7B7");
            StartStopBtn.Content = "Stop Server";
            StartStopBtn.Background = (SolidColorBrush)new BrushConverter().ConvertFromString("#B91C1C")!;
        }
        else
        {
            SetStatusIndicator("STOPPED", "#F59E0B", "#FDE68A");
            StartStopBtn.Content = "Start Server";
            StartStopBtn.Background = (SolidColorBrush)FindResource("AccentBlue");
        }

        KpiSessions.Text = status.ActiveSessions.Count.ToString();
        KpiShares.Text = status.ShareCount.ToString();
        KpiUsers.Text = status.UserCount.ToString();

        var p445 = status.Port445;
        var p445Text = p445.IsPortBusy
            ? $"Active ({p445.OwningProcessName}) | Lanman: {p445.LanmanServerStatus}"
            : $"Free | Lanman: {p445.LanmanServerStatus}";
        KpiPort445.Text = p445Text;
        ToolsPortDetailText.Text = $"TCP Port {status.Port}: {p445Text}";

        _sessions.Clear();
        foreach (var s in status.ActiveSessions)
        {
            _sessions.Add(s);
        }

        if (_trayIcon is not null)
        {
            _trayIcon.Text = _isServerRunning
                ? $"OpenSMB — Running ({status.ActiveSessions.Count} active sessions)"
                : "OpenSMB — Stopped";
        }

        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            FooterLogText.Text = $"Last error: {status.LastError}";
        }
    }

    private void SetStatusIndicator(string text, string dotHex, string textHex)
    {
        StatusBadgeText.Text = text;
        StatusDot.Fill = (SolidColorBrush)new BrushConverter().ConvertFromString(dotHex)!;
        StatusBadgeText.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(textHex)!;
    }

    // --- Actions ---
    private async void StartStopBtn_Click(object sender, RoutedEventArgs e)
    {
        var cmd = _isServerRunning ? PipeCommands.StopServer : PipeCommands.StartServer;
        var resp = await _pipe.SendCommandAsync(cmd);
        FooterLogText.Text = resp.Message;
        await RefreshStatusAsync();
    }

    private void CopyLanPathBtn_Click(object sender, RoutedEventArgs e)
    {
        Wpf.Clipboard.SetText(HostLanBannerText.Text);
        FooterLogText.Text = $"Copied to clipboard: {HostLanBannerText.Text}";
    }

    private void BrowseFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "Select a local folder to share via OpenSMB",
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            NewSharePathBox.Text = dialog.SelectedPath;
            var folderName = Path.GetFileName(dialog.SelectedPath.TrimEnd('\\'));
            if (!string.IsNullOrWhiteSpace(folderName))
            {
                NewShareNameBox.Text = folderName.Replace(" ", "_");
            }
        }
    }

    private void AddShareBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = NewShareNameBox.Text.Trim();
        var path = NewSharePathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path))
        {
            Wpf.MessageBox.Show("Enter both Share Name and Local Folder Path.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_shares.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Wpf.MessageBox.Show($"A share named '{name}' already exists.", "Duplicate Share", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _shares.Add(new ShareConfig
        {
            Name = name,
            LocalPath = path,
            AllowAllAuthenticatedRead = true,
            AllowAllAuthenticatedWrite = NewShareAllowWriteCheck.IsChecked == true,
            IsEnabled = true
        });
        UpdateQuickAccessText();
        FooterLogText.Text = $"Added share '{name}'. Click 'Save & Reload Server' to apply.";
    }

    private void CopyShareUncBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            var unc = $@"\\{_hostLanIp}\{selected.Name}";
            Wpf.Clipboard.SetText(unc);
            FooterLogText.Text = $"Copied UNC path: {unc}";
        }
    }

    private void CopyNetUseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            var cmd = $@"net use Z: \\{_hostLanIp}\{selected.Name} /user:admin <password> /persistent:yes";
            Wpf.Clipboard.SetText(cmd);
            FooterLogText.Text = $"Copied command: {cmd}";
        }
    }

    private void OpenShareFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected && Directory.Exists(selected.LocalPath))
        {
            Process.Start("explorer.exe", selected.LocalPath);
        }
    }

    private void ToggleShareBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            selected.IsEnabled = !selected.IsEnabled;
            SharesGrid.Items.Refresh();
            FooterLogText.Text = $"Share '{selected.Name}' set to {(selected.IsEnabled ? "Enabled" : "Disabled")}. Click 'Save & Reload Server'.";
        }
    }

    private void RemoveShareBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            _shares.Remove(selected);
            UpdateQuickAccessText();
            FooterLogText.Text = $"Removed share '{selected.Name}'. Click 'Save & Reload Server' to apply.";
        }
    }

    private void AddUserBtn_Click(object sender, RoutedEventArgs e)
    {
        var username = NewUserBox.Text.Trim();
        var password = NewPassBox.Password;
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            Wpf.MessageBox.Show("Enter both Username and Password.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_users.Any(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase)))
        {
            Wpf.MessageBox.Show($"User '{username}' already exists. Use 'Reset Selected Password' to change their password.", "Duplicate User", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _users.Add(new UserConfig { Username = username, Password = password, IsEnabled = true });
        NewPassBox.Clear();
        FooterLogText.Text = $"Added user '{username}'. Click 'Save & Reload Server' to apply.";
    }

    private void ResetPasswordBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is not UserConfig selected)
        {
            Wpf.MessageBox.Show("Select a user row first, type the new password in the password box, then click Reset.", "Select User", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (string.IsNullOrWhiteSpace(NewPassBox.Password))
        {
            Wpf.MessageBox.Show("Type the new password in the Password box first.", "Password Required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        selected.Password = NewPassBox.Password;
        NewPassBox.Clear();
        FooterLogText.Text = $"Password updated for '{selected.Username}'. Click 'Save & Reload Server' to apply.";
    }

    private void ToggleUserBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is UserConfig selected)
        {
            selected.IsEnabled = !selected.IsEnabled;
            UsersGrid.Items.Refresh();
            FooterLogText.Text = $"User '{selected.Username}' set to {(selected.IsEnabled ? "Enabled" : "Disabled")}. Click 'Save & Reload Server'.";
        }
    }

    private void RemoveUserBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is UserConfig selected)
        {
            _users.Remove(selected);
            FooterLogText.Text = $"Removed user '{selected.Username}'. Click 'Save & Reload Server' to apply.";
        }
    }

    private async void SaveConfigBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.Shares = _shares.ToList();
        _config.Users = _users.ToList();

        var resp = await _pipe.SendCommandAsync(PipeCommands.SaveConfigAndReload, _config);
        FooterLogText.Text = resp.Message;
        UpdateQuickAccessText();
        await RefreshStatusAsync();
    }

    private async void FreePortBtn_Click(object sender, RoutedEventArgs e)
    {
        var confirm = Wpf.MessageBox.Show(
            "This will disable built-in Windows File Sharing (LanmanServer/srv2/srvnet) so OpenSMB can bind TCP Port 445.\n\nOutbound SMB access from this PC will remain working. Continue?",
            "Free TCP Port 445",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        var resp = await _pipe.SendCommandAsync(PipeCommands.FreePort445, timeoutMs: 20000);
        FooterLogText.Text = resp.Message;
        Wpf.MessageBox.Show(resp.Message, "Port 445", MessageBoxButton.OK, resp.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await RefreshStatusAsync();
    }

    private async void RestoreWinBtn_Click(object sender, RoutedEventArgs e)
    {
        var resp = await _pipe.SendCommandAsync(PipeCommands.RestoreWindowsSharing, timeoutMs: 20000);
        FooterLogText.Text = resp.Message;
        Wpf.MessageBox.Show(resp.Message, "Restore Windows Sharing", MessageBoxButton.OK, resp.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await RefreshStatusAsync();
    }

    private void OpenConfigFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenSMB");
        Directory.CreateDirectory(dir);
        Process.Start("explorer.exe", dir);
    }
}

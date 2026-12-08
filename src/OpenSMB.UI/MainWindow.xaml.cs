using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OpenSMB.Core.Ipc;
using OpenSMB.Core.Models;
using OpenSMB.UI.Services;

namespace OpenSMB.UI;

public partial class MainWindow : Window
{
    private readonly PipeControlClient _pipe = new();
    private readonly DispatcherTimer _pollTimer;

    private AppConfig _config = new();
    private bool _isServerRunning;

    private readonly ObservableCollection<ActiveSessionDto> _sessions = new();
    private readonly ObservableCollection<ShareConfig> _shares = new();
    private readonly ObservableCollection<UserConfig> _users = new();

    public MainWindow()
    {
        InitializeComponent();

        SessionsGrid.ItemsSource = _sessions;
        SharesGrid.ItemsSource = _shares;
        UsersGrid.ItemsSource = _users;

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pollTimer.Tick += async (_, _) => await RefreshStatusAsync();

        Loaded += async (_, _) =>
        {
            await LoadConfigAsync();
            await RefreshStatusAsync();
            _pollTimer.Start();
        };
    }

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
    }

    private async Task RefreshStatusAsync()
    {
        var (ok, status, msg) = await _pipe.GetStatusAsync();
        if (!ok || status is null)
        {
            _isServerRunning = false;
            SetBadge("SERVICE OFFLINE", "#7F1D1D", "#FCA5A5");
            StartStopBtn.Content = "Start Server";
            KpiPort445.Text = "Service offline";
            FooterLogText.Text = msg;
            return;
        }

        _isServerRunning = status.IsRunning;
        if (_isServerRunning)
        {
            SetBadge($"RUNNING :{status.Port}", "#065F46", "#6EE7B7");
            StartStopBtn.Content = "Stop Server";
        }
        else
        {
            SetBadge("STOPPED", "#78350F", "#FDE68A");
            StartStopBtn.Content = "Start Server";
        }

        KpiSessions.Text = status.ActiveSessions.Count.ToString();
        KpiShares.Text = status.ShareCount.ToString();
        KpiUsers.Text = status.UserCount.ToString();

        var p445 = status.Port445;
        KpiPort445.Text = p445.IsPortBusy
            ? $"Busy ({p445.OwningProcessName}) | Lanman: {p445.LanmanServerStatus}"
            : $"Free | Lanman: {p445.LanmanServerStatus}";

        _sessions.Clear();
        foreach (var s in status.ActiveSessions)
        {
            _sessions.Add(s);
        }

        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            FooterLogText.Text = $"Last error: {status.LastError}";
        }
    }

    private void SetBadge(string text, string bgHex, string fgHex)
    {
        StatusBadgeText.Text = text;
        StatusBadge.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(bgHex)!;
        StatusBadgeText.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(fgHex)!;
    }

    private async void StartStopBtn_Click(object sender, RoutedEventArgs e)
    {
        var cmd = _isServerRunning ? PipeCommands.StopServer : PipeCommands.StartServer;
        var resp = await _pipe.SendCommandAsync(cmd);
        FooterLogText.Text = resp.Message;
        await RefreshStatusAsync();
    }

    private async void FreePortBtn_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "This will stop and disable Windows built-in File Sharing (LanmanServer) so OpenSMB can bind TCP Port 445.\n\nOutbound SMB access from this PC will remain working. Continue?",
            "Free TCP Port 445",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        var resp = await _pipe.SendCommandAsync(PipeCommands.FreePort445, timeoutMs: 20000);
        FooterLogText.Text = resp.Message;
        MessageBox.Show(resp.Message, "Port 445", MessageBoxButton.OK, resp.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await RefreshStatusAsync();
    }

    private async void RestoreWinBtn_Click(object sender, RoutedEventArgs e)
    {
        var resp = await _pipe.SendCommandAsync(PipeCommands.RestoreWindowsSharing, timeoutMs: 20000);
        FooterLogText.Text = resp.Message;
        MessageBox.Show(resp.Message, "Restore Windows Sharing", MessageBoxButton.OK, resp.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await RefreshStatusAsync();
    }

    private void AddShareBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = NewShareNameBox.Text.Trim();
        var path = NewSharePathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show("Enter both Share Name and Local Folder Path.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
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
    }

    private void RemoveShareBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            _shares.Remove(selected);
        }
    }

    private void AddUserBtn_Click(object sender, RoutedEventArgs e)
    {
        var username = NewUserBox.Text.Trim();
        var password = NewPassBox.Password;
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            MessageBox.Show("Enter both Username and Password.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _users.Add(new UserConfig
        {
            Username = username,
            Password = password,
            IsEnabled = true
        });
        NewPassBox.Clear();
    }

    private void RemoveUserBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is UserConfig selected)
        {
            _users.Remove(selected);
        }
    }

    private async void SaveConfigBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.Shares = _shares.ToList();
        _config.Users = _users.ToList();

        var resp = await _pipe.SendCommandAsync(PipeCommands.SaveConfigAndReload, _config);
        FooterLogText.Text = resp.Message;
        await RefreshStatusAsync();
    }
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenSMB.Core.Ipc;
using OpenSMB.Core.Models;
using OpenSMB.Core.Security;
using OpenSMB.UI.Services;
using Wpf = System.Windows;
using WinForms = System.Windows.Forms;

namespace OpenSMB.UI;

public partial class MainWindow : Window
{
    private const string AppVersion = "v1.4.6";
    private const string GitHubRepoUrl = "https://github.com/yeasir19/OpenSMB";
    private const string GitHubReleasesUrl = "https://github.com/yeasir19/OpenSMB/releases";
    private const string CreatorProfileUrl = "https://github.com/yeasir19";
    private const string RegistryPrefsPath = @"Software\OpenSMB";
    private const string RegistryRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "OpenSMB";
    private const string SkippedVersionValueName = "SkippedUpdateVersion";
    private static readonly char[] InvalidShareChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

    private sealed class EndpointOption
    {
        public string Address { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public override string ToString() => Label;
    }

    public sealed class ShareUserPermissionRow
    {
        public string Username { get; set; } = string.Empty;
        public string AccessLevel { get; set; } = "None";
    }

    private readonly PipeControlClient _pipe = new();
    private readonly GitHubUpdaterService _updater = new();
    private readonly DispatcherTimer _pollTimer;

    private WinForms.NotifyIcon? _trayIcon;
    private bool _allowExit;
    private bool _trayHintShown;

    private AppConfig _config = new();
    private ServerStatusDto? _lastStatus;
    private UpdateCheckResult? _pendingUpdate;
    private bool _isServerRunning;
    private string _selectedHostAddress = Environment.MachineName;
    private UIElement? _currentPage;

    // Modal state
    private int _editingShareIndex = -1;
    private string? _editingShareOriginalName;
    private int _editingUserIndex = -1;
    private UserConfig? _editingUserOriginal;
    private TaskCompletionSource<bool>? _alertTcs;

    private readonly ObservableCollection<ActiveSessionDto> _sessions = new();
    private readonly ObservableCollection<ShareConfig> _shares = new();
    private readonly ObservableCollection<UserConfig> _users = new();
    private readonly ObservableCollection<ShareUserPermissionRow> _sharePermissionRows = new();
    private readonly List<EndpointOption> _endpointOptions = new();
    private List<string> _rawLogLines = new();

    public MainWindow()
    {
        InitializeComponent();

        _currentPage = PageDashboard;
        AboutVersionText.Text = AppVersion;

        SessionsGrid.ItemsSource = _sessions;
        SharesGrid.ItemsSource = _shares;
        UsersGrid.ItemsSource = _users;
        ModalUserPermGrid.ItemsSource = _sharePermissionRows;

        CollectionViewSource.GetDefaultView(_shares).Filter = FilterShareItem;
        CollectionViewSource.GetDefaultView(_users).Filter = FilterUserItem;

        PopulateNetworkOptions();
        InitializeSystemTray();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pollTimer.Tick += async (_, _) => await RefreshStatusAsync();

        if (App.StartMinimized)
        {
            ShowInTaskbar = false;
            WindowState = WindowState.Minimized;
            Hide();
        }

        Loaded += async (_, _) =>
        {
            await LoadConfigAsync();
            await RefreshStatusAsync();
            UpdateQuickAccessText();
            _pollTimer.Start();
            _ = CheckUpdateQuietlyAsync();
        };

        Closing += MainWindow_Closing;
    }

    // --- Centered In-Window Dialog Helper ---
    private Task ShowInfoAsync(string title, string message)
    {
        return ShowOverlayAlertAsync(title, message, isConfirm: false, okLabel: "OK");
    }

    private Task<bool> ShowConfirmAsync(string title, string message, string yesLabel = "Yes", string noLabel = "Cancel")
    {
        return ShowOverlayAlertAsync(title, message, isConfirm: true, okLabel: yesLabel, cancelLabel: noLabel);
    }

    private Task<bool> ShowOverlayAlertAsync(string title, string message, bool isConfirm, string okLabel = "OK", string cancelLabel = "Cancel")
    {
        _alertTcs?.TrySetResult(false);
        _alertTcs = new TaskCompletionSource<bool>();

        AlertTitleText.Text = title;
        AlertMessageText.Text = message;
        AlertOkBtn.Content = okLabel;
        AlertCancelBtn.Content = cancelLabel;
        AlertCancelBtn.Visibility = isConfirm ? Visibility.Visible : Visibility.Collapsed;
        AlertOverlay.Visibility = Visibility.Visible;

        return _alertTcs.Task;
    }

    private void AlertOkBtn_Click(object sender, RoutedEventArgs e)
    {
        AlertOverlay.Visibility = Visibility.Collapsed;
        _alertTcs?.TrySetResult(true);
    }

    private void AlertCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        AlertOverlay.Visibility = Visibility.Collapsed;
        _alertTcs?.TrySetResult(false);
    }

    // --- System Tray ---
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
            Text = "OpenSMB — Local Network File Sharing",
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

        var copyIpItem = new WinForms.ToolStripMenuItem($"Copy Host ({_selectedHostAddress})");
        copyIpItem.Click += (_, _) => Dispatcher.Invoke(() => Wpf.Clipboard.SetText(_selectedHostAddress));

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

    public void RestoreFromTray()
    {
        Dispatcher.Invoke(() =>
        {
            ShowInTaskbar = true;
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

    // --- Network Detection ---
    private void PopulateNetworkOptions()
    {
        _endpointOptions.Clear();
        var rankedIps = DetectRankedLanIps();

        foreach (var (ip, adapterName, _) in rankedIps)
        {
            _endpointOptions.Add(new EndpointOption { Address = ip, Label = $"{ip} ({adapterName})" });
        }

        _endpointOptions.Add(new EndpointOption
        {
            Address = Environment.MachineName,
            Label = $"{Environment.MachineName} (Computer Name)"
        });

        HostEndpointCombo.ItemsSource = null;
        HostEndpointCombo.ItemsSource = _endpointOptions;
        if (_endpointOptions.Count > 0)
        {
            HostEndpointCombo.SelectedIndex = 0;
            _selectedHostAddress = _endpointOptions[0].Address;
        }

        var bindItems = new List<EndpointOption>
        {
            new() { Address = "0.0.0.0", Label = "0.0.0.0 (All Network Interfaces)" }
        };
        foreach (var (ip, adapterName, _) in rankedIps)
        {
            bindItems.Add(new EndpointOption { Address = ip, Label = $"{ip} ({adapterName})" });
        }

        BindAddressCombo.ItemsSource = bindItems;
        BindAddressCombo.SelectedValuePath = nameof(EndpointOption.Address);
    }

    private static List<(string Ip, string Name, int Priority)> DetectRankedLanIps()
    {
        var results = new List<(string Ip, string Name, int Priority)>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                string desc = (ni.Name + " " + ni.Description).ToLowerInvariant();
                bool isVirtual =
                    desc.Contains("hyper-v") ||
                    desc.Contains("wsl") ||
                    desc.Contains("vethernet") ||
                    desc.Contains("virtualbox") ||
                    desc.Contains("vmware") ||
                    desc.Contains("docker") ||
                    desc.Contains("tailscale") ||
                    desc.Contains("wireguard") ||
                    desc.Contains("vpn") ||
                    desc.Contains("loopback");

                int priority = isVirtual ? 3 :
                    ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 :
                    ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 2;

                foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(addr.Address))
                    {
                        var ip = addr.Address.ToString();
                        if (!ip.StartsWith("169.254."))
                        {
                            results.Add((ip, ni.Name, priority));
                        }
                    }
                }
            }
        }
        catch { }

        return results
            .OrderBy(x => x.Priority)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void HostEndpointCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (HostEndpointCombo.SelectedItem is EndpointOption opt)
        {
            _selectedHostAddress = opt.Address;
            UpdateQuickAccessText();
        }
    }

    private string GetSampleUsername() =>
        _users.FirstOrDefault(u => u.IsEnabled)?.Username
        ?? _users.FirstOrDefault()?.Username
        ?? "<username>";

    private void UpdateQuickAccessText()
    {
        var firstShare = _shares.FirstOrDefault(s => s.IsEnabled)?.Name;
        var sampleUser = GetSampleUsername();

        if (string.IsNullOrWhiteSpace(firstShare))
        {
            HostLanBannerText.Text = $@"\\{_selectedHostAddress}  (Add a shared folder first)";
            ClientGuideText.Text =
                $"No active shared folders yet.\n" +
                $"Go to 'Shared Folders' to pick a folder, then open it from another PC using:\n" +
                $"  \\\\{_selectedHostAddress}\\<ShareName>";
        }
        else
        {
            HostLanBannerText.Text = $@"\\{_selectedHostAddress}\{firstShare}";
            ClientGuideText.Text =
                $"Open in Windows File Explorer:\n  \\\\{_selectedHostAddress}\\{firstShare}\n\n" +
                $"Map as a Network Drive (Command Prompt / PowerShell):\n  net use Z: \\\\{_selectedHostAddress}\\{firstShare} /user:{sampleUser} <password> /persistent:yes";
        }
    }

    // --- Smooth Navigation ---
    private void ShowPage(UIElement activePage, Wpf.Controls.Button activeBtn)
    {
        if (ReferenceEquals(_currentPage, activePage)) return;

        PageDashboard.Visibility = Visibility.Collapsed;
        PageSessions.Visibility = Visibility.Collapsed;
        PageShares.Visibility = Visibility.Collapsed;
        PageUsers.Visibility = Visibility.Collapsed;
        PageSettings.Visibility = Visibility.Collapsed;
        PageLogs.Visibility = Visibility.Collapsed;
        PageAbout.Visibility = Visibility.Collapsed;

        activePage.Opacity = 0;
        activePage.Visibility = Visibility.Visible;
        _currentPage = activePage;

        var fade = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        activePage.BeginAnimation(OpacityProperty, fade);

        foreach (var btn in new[] { NavDashboardBtn, NavSessionsBtn, NavSharesBtn, NavUsersBtn, NavSettingsBtn, NavLogsBtn, NavAboutBtn })
        {
            btn.Tag = null;
        }

        activeBtn.Tag = "Active";
    }

    private void NavDashboardBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageDashboard, NavDashboardBtn);
    private async void NavSessionsBtn_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(PageSessions, NavSessionsBtn);
        await RefreshStatusAsync();
    }
    private void NavSharesBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageShares, NavSharesBtn);
    private void NavUsersBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageUsers, NavUsersBtn);
    private void NavSettingsBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageSettings, NavSettingsBtn);
    private async void NavLogsBtn_Click(object sender, RoutedEventArgs e)
    {
        ShowPage(PageLogs, NavLogsBtn);
        await RefreshLogsAsync();
    }
    private void NavAboutBtn_Click(object sender, RoutedEventArgs e) => ShowPage(PageAbout, NavAboutBtn);

    private void SidebarStatus_Click(object sender, MouseButtonEventArgs e) => ShowPage(PageSettings, NavSettingsBtn);
    private async void KpiSessions_Click(object sender, MouseButtonEventArgs e)
    {
        ShowPage(PageSessions, NavSessionsBtn);
        await RefreshStatusAsync();
    }
    private void KpiShares_Click(object sender, MouseButtonEventArgs e) => ShowPage(PageShares, NavSharesBtn);
    private void KpiUsers_Click(object sender, MouseButtonEventArgs e) => ShowPage(PageUsers, NavUsersBtn);
    private void KpiPort445_Click(object sender, MouseButtonEventArgs e) => ShowPage(PageSettings, NavSettingsBtn);

    // --- IPC Data ---
    private async Task LoadConfigAsync()
    {
        var (ok, cfg, _) = await _pipe.GetConfigAsync();
        if (!ok || cfg is null) return;

        _config = cfg;
        _shares.Clear();
        foreach (var s in _config.Shares) _shares.Add(s);

        _users.Clear();
        foreach (var u in _config.Users) _users.Add(u);

        PopulateSettingsControls(_config.Server);
        UpdateQuickAccessText();
    }

    private void PopulateSettingsControls(ServerSettings s)
    {
        BindAddressCombo.SelectedValue = s.BindAddress;
        if (BindAddressCombo.SelectedIndex < 0 && BindAddressCombo.Items.Count > 0)
        {
            BindAddressCombo.SelectedIndex = 0;
        }

        SettingSmb3Check.IsChecked = s.EnableSmb3;
        SettingSmb2Check.IsChecked = s.EnableSmb2;
        SettingSmb1Check.IsChecked = s.EnableSmb1;
        SettingAutoFreePortCheck.IsChecked = s.AutoFreePort445;
        SettingIdleTimeoutCombo.SelectedValue = s.IdleTimeoutMinutes.ToString();
        if (SettingIdleTimeoutCombo.SelectedIndex < 0) SettingIdleTimeoutCombo.SelectedIndex = 0;

        IpFilterModeCombo.SelectedValue = string.IsNullOrWhiteSpace(s.IpFilterMode) ? IpFilterModes.Disabled : s.IpFilterMode;
        if (IpFilterModeCombo.SelectedIndex < 0) IpFilterModeCombo.SelectedIndex = 0;
        IpRulesBox.Text = string.Join(Environment.NewLine, s.IpRules ?? new List<string>());
        SettingStartWithWindowsCheck.IsChecked = IsWindowsStartupEnabled();
    }

    private async Task RefreshStatusAsync()
    {
        var (ok, status, msg) = await _pipe.GetStatusAsync();
        if (!ok || status is null)
        {
            _isServerRunning = false;
            _lastStatus = null;
            SetStatusIndicator("SERVICE OFFLINE", "#EF4444", "#FCA5A5");
            StartStopBtn.Content = "Start Server";
            KpiPort445.Text = "Service offline";
            RebootBanner.Visibility = Visibility.Collapsed;
            SetupOverlay.Visibility = Visibility.Collapsed;
            ToolsPortDetailText.Text = msg;
            UseOpenSmbPortBtn.IsEnabled = true;
            UseOpenSmbPortBtn.Content = "Use OpenSMB on Port 445";
            return;
        }

        _lastStatus = status;
        _isServerRunning = status.IsRunning;

        if (_isServerRunning)
        {
            SetStatusIndicator($"RUNNING :{status.Port}", "#10B981", "#6EE7B7");
            StartStopBtn.Content = "Stop Server";
            StartStopBtn.Background = (SolidColorBrush)new BrushConverter().ConvertFromString("#B91C1C")!;
        }
        else
        {
            SetStatusIndicator(status.NeedsInitialSetup ? "SETUP REQUIRED" : "STOPPED", "#F59E0B", "#FDE68A");
            StartStopBtn.Content = "Start Server";
            StartStopBtn.Background = (SolidColorBrush)FindResource("AccentBlue");
        }

        SetupOverlay.Visibility = status.NeedsInitialSetup ? Visibility.Visible : Visibility.Collapsed;
        RebootBanner.Visibility = status.Port445.RequiresRebootToFreePort ? Visibility.Visible : Visibility.Collapsed;

        KpiSessions.Text = status.ActiveSessions.Count.ToString();
        NavSessionsLabel.Text = status.ActiveSessions.Count > 0
            ? $"Sessions ({status.ActiveSessions.Count})"
            : "Sessions";
        KpiShares.Text = status.ShareCount.ToString();
        KpiUsers.Text = status.UserCount.ToString();

        KpiReadSpeed.Text = FormatRate(status.ReadBytesPerSec);
        KpiWriteSpeed.Text = FormatRate(status.WriteBytesPerSec);
        KpiTotalRead.Text = FormatBytes(status.TotalBytesRead);
        KpiTotalWritten.Text = FormatBytes(status.TotalBytesWritten);

        var p445 = status.Port445;
        var p445Text = p445.IsPortBusy
            ? $"Active ({p445.OwningProcessName}) | Windows Sharing: {p445.LanmanServerStatus}"
            : $"Free | Windows Sharing: {p445.LanmanServerStatus}";
        KpiPort445.Text = p445Text;
        ToolsPortDetailText.Text = $"Port {status.Port}: {p445Text}";

        bool openSmbActiveOn445 = p445.IsOwnedByOpenSmb && status.IsRunning;
        UseOpenSmbPortBtn.IsEnabled = !openSmbActiveOn445;
        UseOpenSmbPortBtn.Content = openSmbActiveOn445 ? "OpenSMB Active on Port 445" : "Use OpenSMB on Port 445";
        UseOpenSmbPortBtn.ToolTip = openSmbActiveOn445
            ? "OpenSMB is currently active on Port 445."
            : "Switch off built-in Windows sharing so OpenSMB can use Port 445.";

        SyncSessionsFlickerFree(status.ActiveSessions);
        UpdateSelectedSessionFiles();

        if (_trayIcon is not null)
        {
            _trayIcon.Text = _isServerRunning
                ? $"OpenSMB — Running ({status.ActiveSessions.Count} connected)"
                : "OpenSMB — Stopped";
        }
    }

    private void SyncSessionsFlickerFree(List<ActiveSessionDto> latest)
    {
        if (_sessions.Count == latest.Count)
        {
            bool identical = true;
            for (int i = 0; i < latest.Count; i++)
            {
                var a = _sessions[i];
                var b = latest[i];
                if (a.ClientEndPoint != b.ClientEndPoint ||
                    a.Username != b.Username ||
                    a.MachineName != b.MachineName ||
                    a.OpenFileCount != b.OpenFileCount ||
                    a.Dialect != b.Dialect ||
                    !a.OpenFiles.SequenceEqual(b.OpenFiles))
                {
                    identical = false;
                    break;
                }
            }

            if (identical) return;
        }

        string? selectedEp = (SessionsGrid.SelectedItem as ActiveSessionDto)?.ClientEndPoint;
        _sessions.Clear();
        foreach (var s in latest)
        {
            _sessions.Add(s);
        }

        if (!string.IsNullOrEmpty(selectedEp))
        {
            var match = _sessions.FirstOrDefault(s => s.ClientEndPoint == selectedEp);
            if (match is not null)
            {
                SessionsGrid.SelectedItem = match;
            }
        }
    }

    private async Task<bool> AutoSaveAndApplyAsync()
    {
        _config.Shares = _shares.ToList();
        _config.Users = _users.ToList();

        var resp = await _pipe.SendCommandAsync(PipeCommands.SaveConfigAndReload, _config);
        if (!resp.Success)
        {
            await ShowInfoAsync("Could Not Apply Changes", resp.Message);
        }

        await LoadConfigAsync();
        await RefreshStatusAsync();
        return resp.Success;
    }

    private void SetStatusIndicator(string text, string dotHex, string textHex)
    {
        StatusBadgeText.Text = text;
        StatusDot.Fill = (SolidColorBrush)new BrushConverter().ConvertFromString(dotHex)!;
        StatusBadgeText.Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(textHex)!;
    }

    // --- Initial Setup ---
    private async void CompleteSetupBtn_Click(object sender, RoutedEventArgs e)
    {
        var username = SetupUsernameBox.Text.Trim();
        var fullName = SetupFullNameBox.Text.Trim();
        var pwd = SetupPasswordBox.Password;
        var confirm = SetupConfirmBox.Password;

        if (string.IsNullOrWhiteSpace(username))
        {
            await ShowInfoAsync("Validation", "Please enter a username.");
            return;
        }

        if (pwd.Length < 6)
        {
            await ShowInfoAsync("Weak Password", "Password must be at least 6 characters long.");
            return;
        }

        if (pwd != confirm)
        {
            await ShowInfoAsync("Validation", "Passwords do not match.");
            return;
        }

        _users.Clear();
        _users.Add(new UserConfig
        {
            Username = username,
            FullName = fullName,
            Password = pwd,
            HasPassword = true,
            IsEnabled = true
        });

        SetupPasswordBox.Clear();
        SetupConfirmBox.Clear();
        SetupFullNameBox.Clear();

        if (await AutoSaveAndApplyAsync())
        {
            var startResp = await _pipe.SendCommandAsync(PipeCommands.StartServer);
            if (!startResp.Success)
            {
                await ShowInfoAsync("Server Start", startResp.Message);
            }
            await RefreshStatusAsync();
        }
    }

    // --- Dashboard & Sessions ---
    private async void StartStopBtn_Click(object sender, RoutedEventArgs e)
    {
        var cmd = _isServerRunning ? PipeCommands.StopServer : PipeCommands.StartServer;
        var resp = await _pipe.SendCommandAsync(cmd);
        if (!resp.Success)
        {
            await ShowInfoAsync("Server Control", resp.Message);
        }
        await RefreshStatusAsync();
    }

    private async void RefreshSessionsBtn_Click(object sender, RoutedEventArgs e) => await RefreshStatusAsync();

    private async void DashCopyDriveCmdBtn_Click(object sender, RoutedEventArgs e)
    {
        var firstShare = _shares.FirstOrDefault(s => s.IsEnabled)?.Name ?? "<ShareName>";
        Wpf.Clipboard.SetText($@"net use Z: \\{_selectedHostAddress}\{firstShare} /user:{GetSampleUsername()} <password> /persistent:yes");

        DashCopyDriveCmdBtn.Content = "Copied!";
        await Task.Delay(1200);
        DashCopyDriveCmdBtn.Content = "Copy Drive Command";
    }

    private async void CopyLanPathBtn_Click(object sender, RoutedEventArgs e)
    {
        var firstShare = _shares.FirstOrDefault(s => s.IsEnabled)?.Name;
        Wpf.Clipboard.SetText(string.IsNullOrWhiteSpace(firstShare)
            ? $@"\\{_selectedHostAddress}"
            : $@"\\{_selectedHostAddress}\{firstShare}");

        CopyLanPathBtn.Content = "Copied!";
        await Task.Delay(1200);
        CopyLanPathBtn.Content = "Copy Path";
    }

    private void SessionsGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateSelectedSessionFiles();

    private void UpdateSelectedSessionFiles()
    {
        if (SessionsGrid.SelectedItem is not ActiveSessionDto session)
        {
            SelectedSessionFilesText.Text = "Click any connected device above to see which files it currently has open.";
            return;
        }

        SelectedSessionFilesText.Text = session.OpenFiles.Count == 0
            ? $"{session.ClientEndPoint} ({session.Username}): No open files right now."
            : $"{session.ClientEndPoint} Open Files: {string.Join(" | ", session.OpenFiles)}";
    }

    private async void DisconnectClientBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SessionsGrid.SelectedItem is not ActiveSessionDto session)
        {
            await ShowInfoAsync("Disconnect Device", "Select a connected device first.");
            return;
        }

        if (!await ShowConfirmAsync("Confirm Disconnect", $"Disconnect {session.ClientEndPoint} ({session.Username})?", "Disconnect"))
        {
            return;
        }

        var resp = await _pipe.DisconnectClientAsync(session.ClientEndPoint);
        if (!resp.Success)
        {
            await ShowInfoAsync("Disconnect Failed", resp.Message);
        }
        await RefreshStatusAsync();
    }

    // --- Shares (In-Window Overlay Modal) ---
    private void BrowseFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (TryBrowseFolder(NewSharePathBox.Text.Trim(), out var chosen))
        {
            NewSharePathBox.Text = chosen;
            var folderName = Path.GetFileName(chosen.TrimEnd('\\'));
            if (!string.IsNullOrWhiteSpace(folderName))
            {
                NewShareNameBox.Text = folderName.Replace(" ", "_");
            }
        }
    }

    private static bool TryBrowseFolder(string currentPath, out string selectedPath)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "Select a local folder to share",
            UseDescriptionForTitle = true
        };
        if (Directory.Exists(currentPath))
        {
            dialog.SelectedPath = currentPath;
        }

        if (dialog.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            selectedPath = dialog.SelectedPath;
            return true;
        }

        selectedPath = string.Empty;
        return false;
    }

    private async void AddShareBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = NewShareNameBox.Text.Trim();
        var path = NewSharePathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path))
        {
            await ShowInfoAsync("Validation", "Enter both a Share Name and Folder Path.");
            return;
        }

        if (_shares.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            await ShowInfoAsync("Duplicate Share", $"A shared folder named '{name}' already exists.");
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

        await AutoSaveAndApplyAsync();
    }

    private void AddShareModalBtn_Click(object sender, RoutedEventArgs e) => OpenShareOverlay(-1, null);
    private void SharesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => EditShareBtn_Click(sender, e);

    private async void EditShareBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is not ShareConfig selected)
        {
            await ShowInfoAsync("Edit Share", "Select a shared folder first.");
            return;
        }

        OpenShareOverlay(_shares.IndexOf(selected), selected);
    }

    private void OpenShareOverlay(int index, ShareConfig? existingShare)
    {
        _editingShareIndex = index;
        _editingShareOriginalName = existingShare?.Name;

        ShareEditorTitleText.Text = existingShare is null ? "Add Shared Folder" : $"Edit Share — {existingShare.Name}";
        ModalShareNameBox.Text = existingShare?.Name ?? string.Empty;
        ModalSharePathBox.Text = existingShare?.LocalPath ?? string.Empty;
        ModalShareEnabledCheck.IsChecked = existingShare?.IsEnabled ?? true;

        if (existingShare is null)
            ModalModeAllReadRadio.IsChecked = true;
        else if (existingShare.AllowAllAuthenticatedWrite)
            ModalModeAllWriteRadio.IsChecked = true;
        else if (existingShare.AllowAllAuthenticatedRead)
            ModalModeAllReadRadio.IsChecked = true;
        else
            ModalModeCustomRadio.IsChecked = true;

        _sharePermissionRows.Clear();
        foreach (var user in _users)
        {
            string level = "None";
            if (existingShare is not null)
            {
                if (existingShare.ReadWriteUsers.Contains(user.Username, StringComparer.OrdinalIgnoreCase))
                    level = "ReadWrite";
                else if (existingShare.ReadOnlyUsers.Contains(user.Username, StringComparer.OrdinalIgnoreCase))
                    level = "Read";
            }

            _sharePermissionRows.Add(new ShareUserPermissionRow { Username = user.Username, AccessLevel = level });
        }

        UpdateModalShareGridState();
        ShareEditorOverlay.Visibility = Visibility.Visible;
        ModalShareNameBox.Focus();
    }

    private void ModalShareAccessMode_Changed(object sender, RoutedEventArgs e) => UpdateModalShareGridState();

    private void UpdateModalShareGridState()
    {
        if (ModalUserPermGrid is null) return;
        ModalUserPermGrid.IsEnabled = ModalModeAllWriteRadio.IsChecked != true;
        ModalUserPermGrid.Opacity = ModalModeAllWriteRadio.IsChecked == true ? 0.45 : 1.0;
    }

    private void ModalShareBrowseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (TryBrowseFolder(ModalSharePathBox.Text.Trim(), out var chosen))
        {
            ModalSharePathBox.Text = chosen;
            if (string.IsNullOrWhiteSpace(ModalShareNameBox.Text))
            {
                var folderName = Path.GetFileName(chosen.TrimEnd('\\'));
                if (!string.IsNullOrWhiteSpace(folderName))
                {
                    ModalShareNameBox.Text = folderName.Replace(" ", "_");
                }
            }
        }
    }

    private void ModalShareCancelBtn_Click(object sender, RoutedEventArgs e) => ShareEditorOverlay.Visibility = Visibility.Collapsed;

    private async void ModalShareSaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = ModalShareNameBox.Text.Trim();
        var path = ModalSharePathBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(InvalidShareChars) >= 0)
        {
            await ShowInfoAsync("Invalid Share Name", "Enter a valid Share Name (cannot be empty or contain \\ / : * ? \" < > |).");
            return;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            await ShowInfoAsync("Validation", "Enter or browse a Local Folder Path.");
            return;
        }

        bool nameTaken = _shares.Any(s =>
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(s.Name, _editingShareOriginalName, StringComparison.OrdinalIgnoreCase));

        if (nameTaken)
        {
            await ShowInfoAsync("Duplicate Share", $"A share named '{name}' already exists.");
            return;
        }

        if (!Directory.Exists(path))
        {
            if (!await ShowConfirmAsync("Folder Not Found", $"The folder '{path}' does not exist yet.\n\nCreate this folder automatically?", "Create"))
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(path);
            }
            catch (Exception ex)
            {
                await ShowInfoAsync("Error", $"Could not create folder: {ex.Message}");
                return;
            }
        }

        bool allowAllRead = ModalModeAllReadRadio.IsChecked == true;
        bool allowAllWrite = ModalModeAllWriteRadio.IsChecked == true;
        var roUsers = _sharePermissionRows.Where(r => r.AccessLevel == "Read").Select(r => r.Username).ToList();
        var rwUsers = _sharePermissionRows.Where(r => r.AccessLevel == "ReadWrite").Select(r => r.Username).ToList();

        if (!allowAllRead && !allowAllWrite && roUsers.Count == 0 && rwUsers.Count == 0)
        {
            if (!await ShowConfirmAsync("No User Access Granted", "No users have access in custom mode yet. Save anyway?", "Save"))
            {
                return;
            }
        }

        var result = new ShareConfig
        {
            Name = name,
            LocalPath = path,
            AllowAllAuthenticatedRead = allowAllRead,
            AllowAllAuthenticatedWrite = allowAllWrite,
            ReadOnlyUsers = roUsers,
            ReadWriteUsers = rwUsers,
            IsEnabled = ModalShareEnabledCheck.IsChecked == true
        };

        if (_editingShareIndex >= 0 && _editingShareIndex < _shares.Count)
            _shares[_editingShareIndex] = result;
        else
            _shares.Add(result);

        ShareEditorOverlay.Visibility = Visibility.Collapsed;
        await AutoSaveAndApplyAsync();
    }

    private void CopyShareUncBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            Wpf.Clipboard.SetText($@"\\{_selectedHostAddress}\{selected.Name}");
        }
    }

    private void CopyNetUseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            Wpf.Clipboard.SetText($@"net use Z: \\{_selectedHostAddress}\{selected.Name} /user:{GetSampleUsername()} <password> /persistent:yes");
        }
    }

    private void OpenShareFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected && Directory.Exists(selected.LocalPath))
        {
            Process.Start("explorer.exe", selected.LocalPath);
        }
    }

    private async void ToggleShareBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            selected.IsEnabled = !selected.IsEnabled;
            await AutoSaveAndApplyAsync();
        }
    }

    private async void RemoveShareBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SharesGrid.SelectedItem is ShareConfig selected)
        {
            if (!await ShowConfirmAsync("Remove Share", $"Stop sharing '{selected.Name}'? (Your files on disk will NOT be deleted.)", "Remove"))
            {
                return;
            }

            _shares.Remove(selected);
            await AutoSaveAndApplyAsync();
        }
    }

    // --- Users (In-Window Overlay Modal) ---
    private void AddUserModalBtn_Click(object sender, RoutedEventArgs e) => OpenUserOverlay(-1, null);
    private void UsersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => EditUserModalBtn_Click(sender, e);

    private async void EditUserModalBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is not UserConfig selected)
        {
            await ShowInfoAsync("Edit User", "Select a user first.");
            return;
        }

        OpenUserOverlay(_users.IndexOf(selected), selected);
    }

    private void OpenUserOverlay(int index, UserConfig? existingUser)
    {
        _editingUserIndex = index;
        _editingUserOriginal = existingUser;

        ModalPasswordBox.Clear();
        ModalConfirmPasswordBox.Clear();

        if (existingUser is null)
        {
            ModalUserTitleText.Text = "Add User";
            ModalUserSubtitleText.Text = "Create a login account for someone connecting to your shared folders.";
            ModalUsernameBox.Text = string.Empty;
            ModalUsernameBox.IsReadOnly = false;
            ModalUsernameBox.Opacity = 1.0;
            ModalFullNameBox.Text = string.Empty;
            ModalPasswordLabelText.Text = "Password *";
            ModalUserEnabledCheck.IsChecked = true;
            ModalUserSaveBtn.Content = "Create User";
            UserEditorOverlay.Visibility = Visibility.Visible;
            ModalUsernameBox.Focus();
        }
        else
        {
            ModalUserTitleText.Text = $"Edit User — {existingUser.Username}";
            ModalUserSubtitleText.Text = "Update name, turn the account on or off, or set a new password.";
            ModalUsernameBox.Text = existingUser.Username;
            ModalUsernameBox.IsReadOnly = true;
            ModalUsernameBox.Opacity = 0.7;
            ModalFullNameBox.Text = existingUser.FullName;
            ModalPasswordLabelText.Text = "New Password (leave blank to keep current password)";
            ModalUserEnabledCheck.IsChecked = existingUser.IsEnabled;
            ModalUserSaveBtn.Content = "Save Changes";
            UserEditorOverlay.Visibility = Visibility.Visible;
            ModalFullNameBox.Focus();
        }
    }

    private void ModalUserCancelBtn_Click(object sender, RoutedEventArgs e) => UserEditorOverlay.Visibility = Visibility.Collapsed;

    private async void ModalUserSaveBtn_Click(object sender, RoutedEventArgs e)
    {
        var username = ModalUsernameBox.Text.Trim();
        var fullName = ModalFullNameBox.Text.Trim();
        var password = ModalPasswordBox.Password;
        var confirm = ModalConfirmPasswordBox.Password;

        if (string.IsNullOrWhiteSpace(username) || username.Contains(' ') || username.Contains('\\') || username.Contains('/'))
        {
            await ShowInfoAsync("Invalid Username", "Enter a valid Username (cannot be empty or contain spaces, \\, or /).");
            return;
        }

        if (_editingUserOriginal is null)
        {
            if (_users.Any(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase)))
            {
                await ShowInfoAsync("Duplicate User", $"User '{username}' already exists.");
                return;
            }

            if (string.IsNullOrEmpty(password))
            {
                await ShowInfoAsync("Password Required", "Password is required for a new user.");
                return;
            }
        }

        if ((!string.IsNullOrEmpty(password) || !string.IsNullOrEmpty(confirm)) && password != confirm)
        {
            await ShowInfoAsync("Validation", "Passwords do not match.");
            return;
        }

        var result = new UserConfig
        {
            Username = username,
            FullName = fullName,
            Password = password,
            HasPassword = !string.IsNullOrEmpty(password) || (_editingUserOriginal?.HasPassword ?? false),
            IsEnabled = ModalUserEnabledCheck.IsChecked == true
        };

        if (_editingUserIndex >= 0 && _editingUserIndex < _users.Count)
            _users[_editingUserIndex] = result;
        else
            _users.Add(result);

        ModalPasswordBox.Clear();
        ModalConfirmPasswordBox.Clear();
        UserEditorOverlay.Visibility = Visibility.Collapsed;
        await AutoSaveAndApplyAsync();
    }

    private async void ToggleUserBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is UserConfig selected)
        {
            selected.IsEnabled = !selected.IsEnabled;
            await AutoSaveAndApplyAsync();
        }
    }

    private async void RemoveUserBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is UserConfig selected)
        {
            if (_users.Count <= 1)
            {
                if (!await ShowConfirmAsync("Remove Last User", "Removing the last user will stop file sharing and return to the Welcome setup screen.\n\nContinue?", "Remove"))
                {
                    return;
                }
            }

            _users.Remove(selected);
            await AutoSaveAndApplyAsync();
        }
    }

    // --- Server Settings & Port 445 ---
    private async void ApplySettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        bool smb1 = SettingSmb1Check.IsChecked == true;
        bool smb2 = SettingSmb2Check.IsChecked == true;
        bool smb3 = SettingSmb3Check.IsChecked == true;
        if (!smb1 && !smb2 && !smb3)
        {
            await ShowInfoAsync("Validation", "Keep at least one compatibility option enabled (SMB 2 or SMB 3 recommended).");
            return;
        }

        var bindIp = BindAddressCombo.SelectedValue?.ToString() ?? "0.0.0.0";
        int idleMinutes = int.TryParse((SettingIdleTimeoutCombo.SelectedValue as string) ?? (SettingIdleTimeoutCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString(), out var m)
            ? m
            : 0;
        var ipFilterMode = (IpFilterModeCombo.SelectedValue as string)
            ?? (IpFilterModeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString()
            ?? IpFilterModes.Disabled;

        var parsedRules = IpRulesBox.Text
            .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var invalidRule = parsedRules.FirstOrDefault(r => !IpFilterEvaluator.IsValidRule(r));
        if (invalidRule is not null)
        {
            await ShowInfoAsync("Invalid IP / Subnet Rule", $"'{invalidRule}' is not a valid IP address or CIDR subnet (example: 192.168.1.0/24).");
            return;
        }

        bool networkChanged =
            !string.Equals(_config.Server.BindAddress, bindIp, StringComparison.OrdinalIgnoreCase) ||
            _config.Server.EnableSmb1 != smb1 ||
            _config.Server.EnableSmb2 != smb2 ||
            _config.Server.EnableSmb3 != smb3 ||
            _config.Server.IdleTimeoutMinutes != idleMinutes;

        if (_isServerRunning && networkChanged && _sessions.Count > 0)
        {
            if (!await ShowConfirmAsync("Restart Sharing", $"Applying network, compatibility, or idle timeout changes will briefly restart sharing and disconnect {_sessions.Count} connected device(s).\n\nContinue?", "Continue"))
            {
                return;
            }
        }

        _config.Server.BindAddress = bindIp;
        _config.Server.Port = ConfigStore.FixedSmbPort;
        _config.Server.EnableSmb1 = smb1;
        _config.Server.EnableSmb2 = smb2;
        _config.Server.EnableSmb3 = smb3;
        _config.Server.AutoFreePort445 = SettingAutoFreePortCheck.IsChecked == true;
        _config.Server.IdleTimeoutMinutes = idleMinutes;
        _config.Server.IpFilterMode = ipFilterMode;
        _config.Server.IpRules = parsedRules;

        SetWindowsStartupEnabled(SettingStartWithWindowsCheck.IsChecked == true);

        if (await AutoSaveAndApplyAsync())
        {
            await ShowInfoAsync("Server Settings", "Server settings saved.");
        }
    }

    private async void FreePortBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!await ShowConfirmAsync("Use OpenSMB on Port 445", "This switches off Windows built-in file sharing so OpenSMB can use standard Port 445.\n\nYou can still access shared folders on other PCs normally. Continue?", "Continue"))
        {
            return;
        }

        var resp = await _pipe.SendCommandAsync(PipeCommands.FreePort445, timeoutMs: 20000);
        await ShowInfoAsync("Port 445", resp.Message);
        await RefreshStatusAsync();
    }

    private async void RestoreWinBtn_Click(object sender, RoutedEventArgs e)
    {
        var resp = await _pipe.SendCommandAsync(PipeCommands.RestoreWindowsSharing, timeoutMs: 20000);
        await ShowInfoAsync("Restore Built-in Windows Sharing", resp.Message);
        await RefreshStatusAsync();
    }

    // --- Search, Filtering & Throughput Formatting ---
    private bool FilterShareItem(object obj)
    {
        if (obj is not ShareConfig share) return false;
        var q = SharesSearchBox?.Text.Trim();
        if (string.IsNullOrEmpty(q)) return true;
        return share.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               share.LocalPath.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private bool FilterUserItem(object obj)
    {
        if (obj is not UserConfig user) return false;
        var q = UsersSearchBox?.Text.Trim();
        if (string.IsNullOrEmpty(q)) return true;
        return user.Username.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               user.FullName.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void SharesSearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        CollectionViewSource.GetDefaultView(_shares)?.Refresh();
    }

    private void UsersSearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        CollectionViewSource.GetDefaultView(_users)?.Refresh();
    }

    private void LogsFilter_Changed(object sender, EventArgs e)
    {
        ApplyLogsFilter();
    }

    private void ApplyLogsFilter()
    {
        if (LogsTextBox is null) return;

        var search = LogsSearchBox?.Text.Trim() ?? string.Empty;
        var filterTag = (LogsFilterCombo?.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "All";

        IEnumerable<string> filtered = _rawLogLines;

        filtered = filterTag switch
        {
            "Info" => filtered.Where(l => l.Contains("[Information]", StringComparison.OrdinalIgnoreCase)),
            "Warning" => filtered.Where(l => l.Contains("[Warning]", StringComparison.OrdinalIgnoreCase)),
            "Error" => filtered.Where(l => l.Contains("[Error]", StringComparison.OrdinalIgnoreCase) ||
                                           l.Contains("[Critical]", StringComparison.OrdinalIgnoreCase)),
            "WarnError" => filtered.Where(l => l.Contains("[Warning]", StringComparison.OrdinalIgnoreCase) ||
                                               l.Contains("[Error]", StringComparison.OrdinalIgnoreCase) ||
                                               l.Contains("[Critical]", StringComparison.OrdinalIgnoreCase)),
            "Auth" => filtered.Where(l => l.Contains("Incoming SMB connection", StringComparison.OrdinalIgnoreCase) ||
                                          l.Contains("Disconnected client", StringComparison.OrdinalIgnoreCase) ||
                                          l.Contains("Auth", StringComparison.OrdinalIgnoreCase) ||
                                          l.Contains("Logon", StringComparison.OrdinalIgnoreCase) ||
                                          l.Contains("[SMB:", StringComparison.OrdinalIgnoreCase)),
            "Security" => filtered.Where(l => l.Contains("[SECURITY]", StringComparison.OrdinalIgnoreCase) ||
                                              l.Contains("Blocked", StringComparison.OrdinalIgnoreCase) ||
                                              l.Contains("Failed", StringComparison.OrdinalIgnoreCase) ||
                                              l.Contains("Denied", StringComparison.OrdinalIgnoreCase)),
            "File" => filtered.Where(l => l.Contains("[FILE]", StringComparison.OrdinalIgnoreCase)),
            "ServerConfig" => filtered.Where(l => l.Contains("OpenSMB started", StringComparison.OrdinalIgnoreCase) ||
                                                  l.Contains("OpenSMB server stopped", StringComparison.OrdinalIgnoreCase) ||
                                                  l.Contains("Mounted share", StringComparison.OrdinalIgnoreCase) ||
                                                  l.Contains("Unmounted share", StringComparison.OrdinalIgnoreCase) ||
                                                  l.Contains("Configuration saved", StringComparison.OrdinalIgnoreCase) ||
                                                  l.Contains("restarting SMB", StringComparison.OrdinalIgnoreCase) ||
                                                  l.Contains("Named Pipe", StringComparison.OrdinalIgnoreCase) ||
                                                  l.Contains("Initial SMB start", StringComparison.OrdinalIgnoreCase)),
            _ => filtered
        };

        if (!string.IsNullOrEmpty(search))
        {
            filtered = filtered.Where(l => l.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var result = filtered.ToList();
        LogsTextBox.Text = result.Count == 0
            ? "(No matching activity log entries.)"
            : string.Join(Environment.NewLine, result);
        LogsTextBox.ScrollToEnd();
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double val = Math.Max(0, bytes);
        int idx = 0;
        while (val >= 1024 && idx < units.Length - 1)
        {
            val /= 1024;
            idx++;
        }
        return idx == 0 ? $"{val:0} {units[idx]}" : $"{val:0.0} {units[idx]}";
    }

    private static string FormatRate(double bytesPerSec) => $"{FormatBytes((long)bytesPerSec)}/s";

    private static bool IsWindowsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryRunPath);
            return key?.GetValue(RunValueName) is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void SetWindowsStartupEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RegistryRunPath);
            if (enabled && !string.IsNullOrEmpty(Environment.ProcessPath))
            {
                key.SetValue(RunValueName, $"\"{Environment.ProcessPath}\" --minimized");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    // --- Activity Logs ---
    private async void RefreshLogsBtn_Click(object sender, RoutedEventArgs e) => await RefreshLogsAsync();

    private async Task RefreshLogsAsync()
    {
        var (ok, lines, msg) = await _pipe.GetLogsAsync();
        if (!ok)
        {
            LogsTextBox.Text = msg;
            return;
        }

        _rawLogLines = lines;
        ApplyLogsFilter();
    }

    private void OpenLogsFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenSMB", "logs");
        Directory.CreateDirectory(dir);
        Process.Start("explorer.exe", dir);
    }

    private async void ExportDiagnosticsBtn_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.SaveFileDialog
        {
            Filter = "ZIP Archive (*.zip)|*.zip",
            FileName = $"OpenSMB-Report-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            Title = "Save Troubleshooting Report"
        };

        if (dialog.ShowDialog() != WinForms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        try
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "OpenSMB_Diag_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                var sanitized = ConfigStore.SanitizeForClient(_config);
                var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(Path.Combine(tempDir, "config-sanitized.json"), JsonSerializer.Serialize(sanitized, jsonOpts));

                if (_lastStatus is not null)
                {
                    File.WriteAllText(Path.Combine(tempDir, "status.json"), JsonSerializer.Serialize(_lastStatus, jsonOpts));
                }

                var logsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenSMB", "logs");
                if (Directory.Exists(logsDir))
                {
                    var destLogs = Path.Combine(tempDir, "logs");
                    Directory.CreateDirectory(destLogs);
                    foreach (var logFile in Directory.EnumerateFiles(logsDir, "*.log"))
                    {
                        File.Copy(logFile, Path.Combine(destLogs, Path.GetFileName(logFile)), overwrite: true);
                    }
                }

                if (File.Exists(dialog.FileName))
                {
                    File.Delete(dialog.FileName);
                }

                ZipFile.CreateFromDirectory(tempDir, dialog.FileName);
                await ShowInfoAsync("Report Saved", $"Report saved (no passwords included):\n{dialog.FileName}");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
        catch (Exception ex)
        {
            await ShowInfoAsync("Error", $"Could not save report: {ex.Message}");
        }
    }

    // --- Auto-Update Popup & GitHub Updater ---
    private static string? GetSkippedUpdateVersion()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPrefsPath);
            return key?.GetValue(SkippedVersionValueName)?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static void SetSkippedUpdateVersion(string version)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RegistryPrefsPath);
            key.SetValue(SkippedVersionValueName, version);
        }
        catch { }
    }

    private async Task CheckUpdateQuietlyAsync()
    {
        try
        {
            var result = await _updater.CheckForUpdateAsync(AppVersion);
            if (!result.IsUpdateAvailable) return;

            _pendingUpdate = result;
            NavAboutLabel.Text = "About (Update Ready)";
            UpdateStatusText.Text = $"A new version ({result.LatestVersion}) is available! You are currently running {result.CurrentVersion}.";
            InstallUpdateBtn.Visibility = string.IsNullOrWhiteSpace(result.InstallerUrl)
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (string.Equals(GetSkippedUpdateVersion(), result.LatestVersion, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (SetupOverlay.Visibility == Visibility.Visible)
            {
                return;
            }

            ShowUpdateAvailablePopup(result);
        }
        catch
        {
            // Quiet startup check should never interrupt offline users
        }
    }

    private void ShowUpdateAvailablePopup(UpdateCheckResult result)
    {
        var pkgLabel = FormatPackageSummary(result);
        UpdatePopupVersionBadge.Text = result.LatestVersion;
        UpdatePopupMessageText.Text = $"OpenSMB {result.LatestVersion} is available (current: {result.CurrentVersion}). Package: {pkgLabel}. You can update now or skip this version.";
        UpdatePopupNotesText.Text = string.IsNullOrWhiteSpace(result.ReleaseNotes)
            ? "Includes stability, security, and feature improvements."
            : result.ReleaseNotes.Trim();
        UpdateNowBtn.Visibility = string.IsNullOrWhiteSpace(result.InstallerUrl) ? Visibility.Collapsed : Visibility.Visible;
        UpdatePopupProgressBar.Visibility = Visibility.Collapsed;
        UpdatePopupProgressBar.Value = 0;
        UpdateOverlay.Visibility = Visibility.Visible;
    }

    private static string FormatPackageSummary(UpdateCheckResult result)
    {
        if (string.IsNullOrWhiteSpace(result.InstallerFileName)) return "Installer";
        var kind = result.IsSlimPackage ? "Slim" : "Standalone";
        var sizePart = result.InstallerSizeBytes > 0 ? $", {FormatBytes(result.InstallerSizeBytes)}" : string.Empty;
        return $"{result.InstallerFileName} ({kind}{sizePart})";
    }

    private void UpdateSkipBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is not null)
        {
            SetSkippedUpdateVersion(_pendingUpdate.LatestVersion);
        }
        UpdateOverlay.Visibility = Visibility.Collapsed;
    }

    private void UpdateLaterBtn_Click(object sender, RoutedEventArgs e)
    {
        UpdateOverlay.Visibility = Visibility.Collapsed;
    }

    private async void UpdateNowBtn_Click(object sender, RoutedEventArgs e)
    {
        await RunInAppUpdateAsync(fromPopup: true);
    }

    private async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        CheckUpdateBtn.Content = "Checking...";
        UpdateStatusText.Text = "Checking GitHub for the latest release...";
        InstallUpdateBtn.Visibility = Visibility.Collapsed;

        try
        {
            var result = await _updater.CheckForUpdateAsync(AppVersion);
            _pendingUpdate = result;

            if (result.IsUpdateAvailable)
            {
                NavAboutLabel.Text = "About (Update Ready)";
                var pkgLabel = FormatPackageSummary(result);
                var notesPreview = string.IsNullOrWhiteSpace(result.ReleaseNotes)
                    ? string.Empty
                    : $"\n\nRelease Notes:\n{result.ReleaseNotes.Trim()}";
                UpdateStatusText.Text = $"Update available: {result.LatestVersion} (Current: {result.CurrentVersion}) — {pkgLabel}{notesPreview}";
                InstallUpdateBtn.Visibility = string.IsNullOrWhiteSpace(result.InstallerUrl)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
            else
            {
                NavAboutLabel.Text = "About";
                UpdateStatusText.Text = $"You are up to date! ({result.CurrentVersion} is the latest release on GitHub.)";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Could not check for updates: {ex.Message}";
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
            CheckUpdateBtn.Content = "Check for Updates";
        }
    }

    private async void InstallUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        await RunInAppUpdateAsync(fromPopup: false);
    }

    private async Task RunInAppUpdateAsync(bool fromPopup)
    {
        if (_pendingUpdate is null || string.IsNullOrWhiteSpace(_pendingUpdate.InstallerUrl))
        {
            return;
        }

        CheckUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.IsEnabled = false;
        UpdateNowBtn.IsEnabled = false;
        UpdateLaterBtn.IsEnabled = false;
        UpdateSkipBtn.IsEnabled = false;

        var activeBar = fromPopup ? UpdatePopupProgressBar : UpdateProgressBar;
        var activeText = fromPopup ? UpdatePopupMessageText : UpdateStatusText;

        activeBar.Visibility = Visibility.Visible;
        activeBar.Value = 0;
        activeText.Text = $"Downloading OpenSMB {_pendingUpdate.LatestVersion}...";

        try
        {
            var progress = new Progress<double>(pct =>
            {
                activeBar.Value = pct;
                activeText.Text = $"Downloading OpenSMB {_pendingUpdate.LatestVersion}... {pct:0}%";
            });

            var installerPath = await _updater.DownloadAndVerifyInstallerAsync(_pendingUpdate, progress);
            activeText.Text = "Verified! Launching installer...";

            if (!fromPopup)
            {
                if (!await ShowConfirmAsync("Install Update", $"OpenSMB {_pendingUpdate.LatestVersion} is ready.\n\nClose OpenSMB and install now? Your settings, users, and shares will be preserved.", "Install"))
                {
                    return;
                }
            }

            Process.Start(new ProcessStartInfo(installerPath)
            {
                Arguments = "/SILENT /LAUNCH=1",
                UseShellExecute = true
            });

            _allowExit = true;
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            Wpf.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            activeText.Text = $"Update failed: {ex.Message}";
            await ShowInfoAsync("Update Error", $"Update failed: {ex.Message}");
        }
        finally
        {
            activeBar.Visibility = Visibility.Collapsed;
            CheckUpdateBtn.IsEnabled = true;
            InstallUpdateBtn.IsEnabled = true;
            UpdateNowBtn.IsEnabled = true;
            UpdateLaterBtn.IsEnabled = true;
            UpdateSkipBtn.IsEnabled = true;
        }
    }

    private void OpenGitHubRepoBtn_Click(object sender, RoutedEventArgs e) => OpenExternalUrl(GitHubRepoUrl);
    private void OpenGitHubReleasesBtn_Click(object sender, RoutedEventArgs e) => OpenExternalUrl(GitHubReleasesUrl);
    private void OpenCreatorProfileBtn_Click(object sender, RoutedEventArgs e) => OpenExternalUrl(CreatorProfileUrl);

    private static async void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            if (Wpf.Application.Current.MainWindow is MainWindow mw)
            {
                await mw.ShowInfoAsync("Error", $"Could not open link: {ex.Message}");
            }
        }
    }
}

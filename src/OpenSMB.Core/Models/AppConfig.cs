using System.Text.Json.Serialization;

namespace OpenSMB.Core.Models;

public sealed class AppConfig
{
    public ServerSettings Server { get; set; } = new();
    public List<UserConfig> Users { get; set; } = new();
    public List<GroupConfig> Groups { get; set; } = new();
    public List<ShareConfig> Shares { get; set; } = new();
}

public sealed class ServerSettings
{
    public string BindAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 445;
    public bool EnableSmb1 { get; set; } = false;
    public bool EnableSmb2 { get; set; } = true;
    public bool EnableSmb3 { get; set; } = true;
    public bool AutoFreePort445 { get; set; } = false;
    public int IdleTimeoutMinutes { get; set; } = 0;
    public bool EnableIpFilter { get; set; } = false;
    public List<string> AllowedIpRules { get; set; } = new();
    public List<string> BlockedIpRules { get; set; } = new();

    // Legacy v1.4 properties retained for seamless migration
    public string IpFilterMode { get; set; } = "Disabled";
    public List<string> IpRules { get; set; } = new();

    public double MaxReadMbPerSec { get; set; } = 0;
    public double MaxWriteMbPerSec { get; set; } = 0;
    public int MinFreeDiskGb { get; set; } = 0;
    public bool EnableAutoBan { get; set; } = true;
    public int AutoBanMaxAttempts { get; set; } = 5;
    public int AutoBanDurationMinutes { get; set; } = 15;

    // Optional FTP Server (Mobile, Cameras, Scanners & Legacy Devices; off by default)
    public bool EnableFtpServer { get; set; } = false;
    public int FtpPort { get; set; } = 21;
    public int FtpPassivePortStart { get; set; } = 50000;
    public int FtpPassivePortEnd { get; set; } = 50099;
    public bool RequireFtps { get; set; } = false;
    public string FtpDefaultShare { get; set; } = string.Empty;
    public bool EnableSilentAutoUpdate { get; set; } = false;
    public int AutoUpdateHour { get; set; } = 3;
    public int AutoUpdateMinute { get; set; } = 0;
    public bool PreventSleepDuringTransfers { get; set; } = false;
}

public sealed class UserConfig : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isEnabled = true;
    private DateTimeOffset? _lastAccessUtc;

    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;

    /// <summary>
    /// Transient plaintext password used only in-memory by the server or when submitting a password change from the UI.
    /// Never persisted to disk or returned from GetConfig.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Password { get; set; } = string.Empty;

    /// <summary>
    /// DPAPI-encrypted password stored on disk in config.json.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string ProtectedPassword { get; set; } = string.Empty;

    public bool HasPassword { get; set; }
    public bool UseWindowsAuth { get; set; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                OnPropertyChanged(nameof(IsEnabled));
                OnPropertyChanged(nameof(StatusDisplay));
            }
        }
    }

    [JsonIgnore]
    public DateTimeOffset? LastAccessUtc
    {
        get => _lastAccessUtc;
        set
        {
            if (_lastAccessUtc != value)
            {
                _lastAccessUtc = value;
                OnPropertyChanged(nameof(LastAccessUtc));
                OnPropertyChanged(nameof(LastAccessDisplay));
            }
        }
    }

    [JsonIgnore]
    public string StatusDisplay => IsEnabled ? "Enabled" : "Disabled";

    [JsonIgnore]
    public string LastAccessDisplay => LastAccessUtc is null
        ? "Never"
        : LastAccessUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    [JsonIgnore]
    public string AuthTypeDisplay => UseWindowsAuth ? "Windows Account" : "OpenSMB Account";

    [JsonIgnore]
    public string PasswordDisplay => UseWindowsAuth
        ? "Windows Credentials"
        : HasPassword ? "Saved securely" : "Not Set";

    [JsonIgnore]
    public bool CanAuthenticate => IsEnabled && (UseWindowsAuth || HasPassword || !string.IsNullOrEmpty(Password));

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
}

/// <summary>
/// A named team of user accounts (local OpenSMB and/or imported Windows accounts),
/// modelled after Windows local groups: folder permissions can be granted to the
/// group once and then apply to every member. Membership is stored as usernames;
/// deleting a group never deletes its member accounts.
/// </summary>
public sealed class GroupConfig
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<string> Members { get; set; } = new();
    public bool IsEnabled { get; set; } = true;

    [JsonIgnore]
    public int MemberCount => Members?.Count ?? 0;

    [JsonIgnore]
    public string MembersDisplay => Members is { Count: > 0 }
        ? string.Join(", ", Members)
        : "(no members)";
}

public sealed class ShareConfig : System.ComponentModel.INotifyPropertyChanged
{
    private long _usedBytes;
    private string _driveHealthStatus = string.Empty;
    private string _driveHealthModel = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string LocalPath { get; set; } = string.Empty;
    public List<string> ReadOnlyUsers { get; set; } = new();
    public List<string> ReadWriteUsers { get; set; } = new();
    public List<string> ReadOnlyGroups { get; set; } = new();
    public List<string> ReadWriteGroups { get; set; } = new();
    public bool AllowAllAuthenticatedRead { get; set; } = true;
    public bool AllowAllAuthenticatedWrite { get; set; } = false;
    public bool IsEnabled { get; set; } = true;
    public int QuotaGb { get; set; } = 0;
    public bool EnableRecycleBin { get; set; } = false;
    public int RecycleBinRetentionDays { get; set; } = 30;

    [JsonIgnore]
    public long UsedBytes
    {
        get => _usedBytes;
        set
        {
            if (_usedBytes != value)
            {
                _usedBytes = value;
                OnPropertyChanged(nameof(UsedBytes));
                OnPropertyChanged(nameof(QuotaDisplay));
            }
        }
    }

    [JsonIgnore]
    public string DriveHealthStatus
    {
        get => _driveHealthStatus;
        set
        {
            if (!string.Equals(_driveHealthStatus, value, StringComparison.Ordinal))
            {
                _driveHealthStatus = value;
                OnPropertyChanged(nameof(DriveHealthStatus));
                OnPropertyChanged(nameof(DriveHealthBadge));
            }
        }
    }

    [JsonIgnore]
    public string DriveHealthModel
    {
        get => _driveHealthModel;
        set
        {
            if (!string.Equals(_driveHealthModel, value, StringComparison.Ordinal))
            {
                _driveHealthModel = value;
                OnPropertyChanged(nameof(DriveHealthModel));
                OnPropertyChanged(nameof(DriveHealthTooltip));
            }
        }
    }

    [JsonIgnore]
    public string SummaryAccess
    {
        get
        {
            int readCount = (ReadOnlyUsers?.Count ?? 0) + (ReadOnlyGroups?.Count ?? 0);
            int readWriteCount = (ReadWriteUsers?.Count ?? 0) + (ReadWriteGroups?.Count ?? 0);

            if (AllowAllAuthenticatedWrite)
            {
                return "All Users (Read/Write)";
            }

            if (AllowAllAuthenticatedRead)
            {
                return readWriteCount > 0
                    ? $"All Users (Read) + {readWriteCount} RW"
                    : "All Users (Read-Only)";
            }

            return $"Custom (R:{readCount} / RW:{readWriteCount})";
        }
    }

    [JsonIgnore]
    public string QuotaDisplay
    {
        get
        {
            if (QuotaGb <= 0) return "Unlimited";
            double usedGb = _usedBytes / (1024d * 1024 * 1024);
            return usedGb >= 0.1
                ? $"{usedGb:0.0} / {QuotaGb} GB"
                : $"{QuotaGb} GB max";
        }
    }

    [JsonIgnore]
    public string RecycleBinDisplay => !EnableRecycleBin
        ? "Off"
        : RecycleBinRetentionDays > 0
            ? $"On ({RecycleBinRetentionDays}d)"
            : "On (Forever)";

    [JsonIgnore]
    public double DriveUsedPercent
    {
        get
        {
            try
            {
                if (string.IsNullOrWhiteSpace(LocalPath)) return 0;
                var root = Path.GetPathRoot(Path.GetFullPath(LocalPath.Trim()));
                if (string.IsNullOrWhiteSpace(root)) return 0;
                var drive = new DriveInfo(root);
                if (!drive.IsReady || drive.TotalSize <= 0) return 0;
                double used = drive.TotalSize - drive.AvailableFreeSpace;
                return Math.Clamp(used * 100.0 / drive.TotalSize, 0, 100);
            }
            catch
            {
                return 0;
            }
        }
    }

    [JsonIgnore]
    public string DriveHealthBadge => string.IsNullOrWhiteSpace(_driveHealthStatus) ? string.Empty : _driveHealthStatus;

    [JsonIgnore]
    public string DriveHealthTooltip => string.IsNullOrWhiteSpace(_driveHealthModel)
        ? DriveFreeDisplay
        : $"{_driveHealthModel} — Health: {(string.IsNullOrWhiteSpace(_driveHealthStatus) ? "Unknown" : _driveHealthStatus)}";

    [JsonIgnore]
    public string DriveFreeDisplay
    {
        get
        {
            try
            {
                if (string.IsNullOrWhiteSpace(LocalPath)) return "-";
                var root = Path.GetPathRoot(Path.GetFullPath(LocalPath.Trim()));
                if (string.IsNullOrWhiteSpace(root)) return "-";
                var drive = new DriveInfo(root);
                if (!drive.IsReady) return "Not ready";
                double freeGb = drive.AvailableFreeSpace / (1024d * 1024 * 1024);
                double totalGb = drive.TotalSize / (1024d * 1024 * 1024);
                var freePart = freeGb >= 100 ? $"{freeGb:0} GB" : freeGb >= 1 ? $"{freeGb:0.0} GB" : $"{drive.AvailableFreeSpace / (1024d * 1024):0} MB";
                var totalPart = totalGb >= 1024 ? $"{totalGb / 1024d:0.0} TB" : $"{totalGb:0} GB";
                return $"{freePart} free / {totalPart}";
            }
            catch
            {
                return "-";
            }
        }
    }

    public bool HasAnyWriteAccess() =>
        AllowAllAuthenticatedWrite ||
        (ReadWriteUsers?.Count ?? 0) > 0 ||
        (ReadWriteGroups?.Count ?? 0) > 0;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
}

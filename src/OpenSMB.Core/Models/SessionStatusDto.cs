namespace OpenSMB.Core.Models;

public sealed class ServerStatusDto
{
    public bool IsRunning { get; set; }
    public bool NeedsInitialSetup { get; set; }
    public int Port { get; set; } = 445;
    public string BindAddress { get; set; } = "0.0.0.0";
    public string MachineName { get; set; } = Environment.MachineName;
    public string LastError { get; set; } = string.Empty;
    public DateTimeOffset? StartedAtUtc { get; set; }
    public Port445StateDto Port445 { get; set; } = new();
    public List<ActiveSessionDto> ActiveSessions { get; set; } = new();
    public int ShareCount { get; set; }
    public int UserCount { get; set; }
    public long TotalBytesRead { get; set; }
    public long TotalBytesWritten { get; set; }
    public double ReadBytesPerSec { get; set; }
    public double WriteBytesPerSec { get; set; }
    public List<AutoBannedIpDto> AutoBannedIps { get; set; } = new();
    public bool IsFtpRunning { get; set; }
    public int FtpPort { get; set; } = 21;
    public string FtpError { get; set; } = string.Empty;
    public int FtpActiveSessionCount { get; set; }
    public int FtpPassivePortStart { get; set; } = 50000;
    public int FtpPassivePortEnd { get; set; } = 50099;
    public int FtpPassivePortsInUse { get; set; }
    public bool FtpTlsEnabled { get; set; }
    public bool FtpRequireTls { get; set; }
    public string FtpCertThumbprint { get; set; } = string.Empty;
    public List<FtpSessionDto> FtpSessions { get; set; } = new();
    public bool IsSleepPrevented { get; set; }
    public Dictionary<string, long> ShareUsedBytes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DiskHealthDto> DiskHealth { get; set; } = new();
    public Dictionary<string, DateTimeOffset> UserLastAccessUtc { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class DiskHealthDto
{
    public string DriveLetter { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string HealthStatus { get; set; } = "Unknown";
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
}

public sealed class FtpSessionDto
{
    public int SessionId { get; set; }
    public string ClientEndPoint { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string ProtocolLabel { get; set; } = "FTP";
    public string CurrentPath { get; set; } = "/";
    public DateTimeOffset ConnectedUtc { get; set; }
}

public sealed class AutoBannedIpDto
{
    public string IpAddress { get; set; } = string.Empty;
    public int FailedAttempts { get; set; }
    public DateTimeOffset BannedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public string RemainingLabel { get; set; } = string.Empty;
}

public sealed class Port445StateDto
{
    public bool IsPortBusy { get; set; }
    public bool IsOwnedByOpenSmb { get; set; }
    public int? OwningPid { get; set; }
    public string OwningProcessName { get; set; } = string.Empty;
    public string LanmanServerStatus { get; set; } = "Unknown";
    public bool RequiresRebootToFreePort { get; set; }
}

public sealed class ActiveSessionDto
{
    public string ClientEndPoint { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Dialect { get; set; } = string.Empty;
    public DateTime CreationTimeUtc { get; set; }
    public int OpenFileCount { get; set; }
    public List<string> OpenFiles { get; set; } = new();
    public List<SessionFileAccessDto> RecentFiles { get; set; } = new();
}

public sealed class SessionFileAccessDto
{
    public string Path { get; set; } = string.Empty;
    public string Access { get; set; } = "Read";
    public int HandleCount { get; set; }
    public bool IsOpen { get; set; }
    public DateTimeOffset FirstOpenedUtc { get; set; }
    public DateTimeOffset LastAccessedUtc { get; set; }
}

public sealed class WindowsAccountDto
{
    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public bool HasEmptyPassword { get; set; }
}

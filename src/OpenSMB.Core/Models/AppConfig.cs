using System.Text.Json.Serialization;

namespace OpenSMB.Core.Models;

public sealed class AppConfig
{
    public ServerSettings Server { get; set; } = new();
    public List<UserConfig> Users { get; set; } = new();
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
}

public sealed class UserConfig
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
}

public sealed class ShareConfig
{
    public string Name { get; set; } = string.Empty;
    public string LocalPath { get; set; } = string.Empty;
    public List<string> ReadOnlyUsers { get; set; } = new();
    public List<string> ReadWriteUsers { get; set; } = new();
    public bool AllowAllAuthenticatedRead { get; set; } = true;
    public bool AllowAllAuthenticatedWrite { get; set; } = false;
    public bool IsEnabled { get; set; } = true;

    [JsonIgnore]
    public string SummaryAccess =>
        AllowAllAuthenticatedWrite ? "All Users (Read/Write)" :
        AllowAllAuthenticatedRead ? "All Users (Read) + Explicit Writers" :
        $"R:{ReadOnlyUsers.Count} / RW:{ReadWriteUsers.Count}";
}

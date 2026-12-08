using System.Text.Json;
using OpenSMB.Core.Models;

namespace OpenSMB.Core.Security;

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    public string ConfigFilePath { get; }

    public ConfigStore(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            ConfigFilePath = customPath;
        }
        else
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var dir = Path.Combine(programData, "OpenSMB");
            ConfigFilePath = Path.Combine(dir, "config.json");
        }
    }

    public AppConfig LoadOrCreateDefault()
    {
        lock (_gate)
        {
            var dir = Path.GetDirectoryName(ConfigFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (!File.Exists(ConfigFilePath))
            {
                var defaultConfig = CreateDefaultConfig();
                Save(defaultConfig);
                return defaultConfig;
            }

            var json = File.ReadAllText(ConfigFilePath);
            return JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? CreateDefaultConfig();
        }
    }

    public void Save(AppConfig config)
    {
        lock (_gate)
        {
            var dir = Path.GetDirectoryName(ConfigFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmpPath = ConfigFilePath + ".tmp";
            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, ConfigFilePath, overwrite: true);
        }
    }

    private static AppConfig CreateDefaultConfig()
    {
        var defaultShareDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
            "OpenSMB_Public");

        return new AppConfig
        {
            Server = new ServerSettings
            {
                BindAddress = "0.0.0.0",
                Port = 445,
                EnableSmb1 = false,
                EnableSmb2 = true,
                EnableSmb3 = true,
                AutoFreePort445 = false
            },
            Users =
            {
                new UserConfig
                {
                    Username = "admin",
                    Password = "ChangeMe123!",
                    IsEnabled = true
                }
            },
            Shares =
            {
                new ShareConfig
                {
                    Name = "Public",
                    LocalPath = defaultShareDir,
                    AllowAllAuthenticatedRead = true,
                    AllowAllAuthenticatedWrite = true,
                    IsEnabled = true
                }
            }
        };
    }
}

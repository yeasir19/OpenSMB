using System.Collections;
using System.Net;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using OpenSMB.Core.Models;
using OpenSMB.Core.Security;
using SMBLibrary;
using SMBLibrary.Authentication.GSSAPI;
using SMBLibrary.Authentication.NTLM;
using SMBLibrary.Server;
using SMBLibrary.Win32;

namespace OpenSMB.Service.Engine;

[SupportedOSPlatform("windows")]
public sealed class OpenSmbServerEngine : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly Port445Manager _port445Manager;
    private readonly ILogger<OpenSmbServerEngine> _logger;
    private readonly object _sync = new();

    private SMBServer? _server;
    private AppConfig _currentConfig;
    private bool _isRunning;
    private DateTimeOffset? _startedAtUtc;
    private string _lastError = string.Empty;

    public OpenSmbServerEngine(
        ConfigStore configStore,
        Port445Manager port445Manager,
        ILogger<OpenSmbServerEngine> logger)
    {
        _configStore = configStore;
        _port445Manager = port445Manager;
        _logger = logger;
        _currentConfig = _configStore.LoadOrCreateDefault();
    }

    public AppConfig GetConfig()
    {
        lock (_sync)
        {
            return _configStore.LoadOrCreateDefault();
        }
    }

    public (bool Success, string Message) Start()
    {
        lock (_sync)
        {
            if (_isRunning)
            {
                return (true, "OpenSMB is already running.");
            }

            _currentConfig = _configStore.LoadOrCreateDefault();
            var settings = _currentConfig.Server;

            if (settings.AutoFreePort445)
            {
                var portState = _port445Manager.InspectPort445(settings.Port);
                if (portState.IsPortBusy && portState.OwningPid != Environment.ProcessId)
                {
                    var freeResult = _port445Manager.FreePort445(settings.Port);
                    if (!freeResult.Success)
                    {
                        _lastError = freeResult.Message;
                        _logger.LogWarning("{Message}", freeResult.Message);
                        return (false, freeResult.Message);
                    }
                }
            }

            try
            {
                var authProvider = new IndependentNTLMAuthenticationProvider(GetUserPassword);
                var gssProvider = new GSSProvider(authProvider);

                var shares = BuildShares(_currentConfig.Shares);
                var bindIp = IPAddress.TryParse(settings.BindAddress, out var parsedIp)
                    ? parsedIp
                    : IPAddress.Any;

                _server = new SMBServer(shares, gssProvider);
                _server.LogEntryAdded += (_, entry) =>
                {
                    var sev = entry.Severity.ToString();
                    if (sev is "Error" or "Critical" or "Warning")
                    {
                        _logger.LogInformation("[SMB:{Severity}] {Source}: {Message}", sev, entry.Source, entry.Message);
                    }
                };

                _server.Start(
                    bindIp,
                    SMBTransportType.DirectTCPTransport,
                    settings.EnableSmb1,
                    settings.EnableSmb2 || settings.EnableSmb3
                );

                _isRunning = true;
                _startedAtUtc = DateTimeOffset.UtcNow;
                _lastError = string.Empty;

                _port445Manager.EnsureFirewallRule(settings.Port);

                var msg = $"OpenSMB started on {bindIp}:{settings.Port} with {shares.Count} share(s).";
                _logger.LogInformation("{Message}", msg);
                return (true, msg);
            }
            catch (Exception ex)
            {
                _isRunning = false;
                _server = null;
                _lastError = ex.Message;
                _logger.LogError(ex, "Failed to start OpenSMB server on port {Port}", settings.Port);
                return (false, $"Start failed: {ex.Message}");
            }
        }
    }

    public (bool Success, string Message) Stop()
    {
        lock (_sync)
        {
            if (!_isRunning || _server is null)
            {
                return (true, "OpenSMB is already stopped.");
            }

            try
            {
                _server.Stop();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error while stopping SMBServer.");
            }
            finally
            {
                _server = null;
                _isRunning = false;
                _startedAtUtc = null;
            }

            _logger.LogInformation("OpenSMB server stopped.");
            return (true, "OpenSMB stopped.");
        }
    }

    public (bool Success, string Message) SaveConfigAndReload(AppConfig updatedConfig)
    {
        lock (_sync)
        {
            _configStore.Save(updatedConfig);
            _currentConfig = updatedConfig;

            if (!_isRunning)
            {
                return (true, "Configuration saved.");
            }

            Stop();
            return Start();
        }
    }

    public ServerStatusDto GetStatus()
    {
        lock (_sync)
        {
            var settings = _currentConfig.Server;
            var status = new ServerStatusDto
            {
                IsRunning = _isRunning,
                Port = settings.Port,
                BindAddress = settings.BindAddress,
                LastError = _lastError,
                StartedAtUtc = _startedAtUtc,
                Port445 = _port445Manager.InspectPort445(settings.Port),
                ShareCount = _currentConfig.Shares.Count(s => s.IsEnabled),
                UserCount = _currentConfig.Users.Count(u => u.IsEnabled)
            };

            if (_isRunning && _server is not null)
            {
                try
                {
                    var sessions = _server.GetSessionsInformation();
                    foreach (var s in sessions)
                    {
                        var openFiles = ExtractOpenFiles(s);
                        status.ActiveSessions.Add(new ActiveSessionDto
                        {
                            ClientEndPoint = s.ClientEndPoint?.ToString() ?? "Unknown",
                            Username = string.IsNullOrEmpty(s.UserName) ? "(Anonymous)" : s.UserName,
                            Dialect = s.Dialect.ToString(),
                            CreationTimeUtc = s.CreationDT.ToUniversalTime(),
                            OpenFileCount = openFiles.Count,
                            OpenFiles = openFiles
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not enumerate active SMB sessions.");
                }
            }

            return status;
        }
    }

    private static List<string> ExtractOpenFiles(SessionInformation session)
    {
        var results = new List<string>();
        try
        {
            var type = session.GetType();
            object? raw = type.GetProperty("OpenFiles")?.GetValue(session)
                          ?? type.GetMethod("GetOpenFiles")?.Invoke(session, null);

            if (raw is IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    if (item is null) continue;
                    var itemType = item.GetType();
                    var shareName = itemType.GetProperty("ShareName")?.GetValue(item)?.ToString() ?? string.Empty;
                    var path = itemType.GetProperty("Path")?.GetValue(item)?.ToString() ?? item.ToString() ?? string.Empty;
                    results.Add(string.IsNullOrEmpty(shareName) ? path : $"{shareName}{path}");
                }
            }
        }
        catch
        {
            // Ignore reflection mismatch across SMBLibrary minor versions
        }

        return results;
    }

    private string? GetUserPassword(string userName)
    {
        var user = _currentConfig.Users.FirstOrDefault(
            u => u.IsEnabled && string.Equals(u.Username, userName, StringComparison.OrdinalIgnoreCase));
        return user?.Password;
    }

    private SMBShareCollection BuildShares(IEnumerable<ShareConfig> shareConfigs)
    {
        var shares = new SMBShareCollection();

        foreach (var cfg in shareConfigs.Where(s => s.IsEnabled))
        {
            if (string.IsNullOrWhiteSpace(cfg.Name) || string.IsNullOrWhiteSpace(cfg.LocalPath))
            {
                continue;
            }

            var shareName = cfg.Name.Trim();
            var normalizedPath = Path.GetFullPath(cfg.LocalPath.Trim()).TrimEnd('\\', '/');
            if (normalizedPath.Length == 2 && normalizedPath[1] == ':')
            {
                normalizedPath += "\\";
            }

            Directory.CreateDirectory(normalizedPath);

            var ntFileStore = new NTDirectoryFileSystem(normalizedPath);
            var share = new FileSystemShare(shareName, ntFileStore);

            var capturedCfg = cfg;
            share.AccessRequested += (_, args) =>
            {
                args.Allow = EvaluateAccess(capturedCfg, args.UserName, args.RequestedAccess);
            };

            shares.Add(share);
            _logger.LogInformation("Mounted share '{ShareName}' -> '{LocalPath}'", shareName, normalizedPath);
        }

        return shares;
    }

    private static bool EvaluateAccess(ShareConfig share, string userName, FileAccess requestedAccess)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            return false;
        }

        bool isReadWriteUser = share.ReadWriteUsers.Any(
            u => string.Equals(u, userName, StringComparison.OrdinalIgnoreCase));
        bool isReadOnlyUser = share.ReadOnlyUsers.Any(
            u => string.Equals(u, userName, StringComparison.OrdinalIgnoreCase));

        bool needsWrite = requestedAccess.HasFlag(FileAccess.Write);

        if (needsWrite)
        {
            return share.AllowAllAuthenticatedWrite || isReadWriteUser;
        }

        return share.AllowAllAuthenticatedRead || share.AllowAllAuthenticatedWrite || isReadOnlyUser || isReadWriteUser;
    }

    public void Dispose()
    {
        Stop();
    }
}
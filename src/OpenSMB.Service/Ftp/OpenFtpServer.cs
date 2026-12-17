using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;
using OpenSMB.Core.Models;
using OpenSMB.Core.Security;
using OpenSMB.Service.Engine;

namespace OpenSMB.Service.Ftp;

/// <summary>
/// Lightweight, standards-compliant FTP &amp; Explicit FTPS (AUTH TLS) server built into OpenSMB
/// for phones, laptops, IP cameras (e.g. Hikvision/Dahua), MFPs/scanners, FileZilla, and browsers.
/// Enforces the exact same Users, Groups, Share permissions, IP Block/Allow rules,
/// Brute-Force Auto-Ban, Bandwidth Speed Caps, Low-Disk Write Protection, and Logs as SMB.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class OpenFtpServer : IDisposable
{
    private readonly Func<AppConfig> _configProvider;
    private readonly TransferStats _transferStats;
    private readonly BruteForceTracker _bruteForceTracker;
    private readonly Action<string> _onUserAuthenticated;
    private readonly ILogger _logger;
    private readonly Func<string, string, bool> _windowsAuthValidator;
    private readonly X509Certificate2 _tlsCert;
    private readonly ShareStorageService? _storageService;
    private readonly Action? _onTransferActivity;
    private readonly SessionAccessTracker _accessTracker = new();

    private readonly ConcurrentDictionary<int, FtpClientSession> _sessions = new();
    private readonly ConcurrentDictionary<int, byte> _inUsePassivePorts = new();
    private readonly object _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private IPAddress _bindIp = IPAddress.Any;
    private bool _useDualMode = true;
    private int _nextSessionId;
    private int _nextPassivePort;

    public bool IsRunning { get; private set; }
    public int Port { get; private set; } = 21;
    public int PassiveStart { get; private set; } = 50000;
    public int PassiveEnd { get; private set; } = 50099;
    public string LastError { get; private set; } = string.Empty;
    public int ActiveSessionCount => GetSessionSnapshots().Count;
    public int ActivePassivePortCount => _inUsePassivePorts.Count;
    public bool IsTlsAvailable => _tlsCert is not null;
    public string CertificateThumbprint => _tlsCert.Thumbprint;

    public OpenFtpServer(
        Func<AppConfig> configProvider,
        TransferStats transferStats,
        BruteForceTracker bruteForceTracker,
        Action<string> onUserAuthenticated,
        ILogger logger,
        Func<string, string, bool>? windowsAuthValidator = null,
        string? tlsCertCachePath = null,
        X509Certificate2? tlsCertificate = null,
        ShareStorageService? storageService = null,
        Action? onTransferActivity = null)
    {
        _configProvider = configProvider;
        _transferStats = transferStats;
        _bruteForceTracker = bruteForceTracker;
        _onUserAuthenticated = onUserAuthenticated;
        _logger = logger;
        _windowsAuthValidator = windowsAuthValidator ?? ValidateWindowsUserDefault;
        _tlsCert = tlsCertificate ?? CreateOrLoadSelfSignedCertificate(tlsCertCachePath, _logger);
        _storageService = storageService;
        _onTransferActivity = onTransferActivity;
    }

    public List<FtpSessionDto> GetSessionSnapshots()
    {
        var all = _sessions.Values.ToList();
        var result = new List<FtpSessionDto>();

        var authenticatedGroups = all
            .Where(s => s.IsAuthenticated)
            .GroupBy(s => $"{s.NormalizedIp}|{s.AuthenticatedUser!.ToUpperInvariant()}", StringComparer.Ordinal);

        var authIps = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grp in authenticatedGroups)
        {
            var ordered = grp.OrderBy(s => s.ConnectedUtc).ToList();
            var primary = ordered[0];
            authIps.Add(primary.NormalizedIp);
            var activePath = ordered
                .Select(s => s.CurrentPath)
                .FirstOrDefault(p => !string.IsNullOrEmpty(p) && p != "/") ?? primary.CurrentPath;

            result.Add(new FtpSessionDto
            {
                SessionId = primary.SessionId,
                ClientEndPoint = primary.RemoteLabel,
                Username = primary.AuthenticatedUser!,
                ProtocolLabel = ordered.Any(s => s.IsEncrypted) ? "FTPS" : "FTP",
                CurrentPath = activePath,
                ConnectedUtc = primary.ConnectedUtc
            });
        }

        // Only surface unauthenticated handshake sockets if that IP has no authenticated session yet
        foreach (var pending in all.Where(s => !s.IsAuthenticated && !authIps.Contains(s.NormalizedIp))
                     .GroupBy(s => s.NormalizedIp, StringComparer.Ordinal)
                     .Select(g => g.OrderBy(s => s.ConnectedUtc).First()))
        {
            result.Add(pending.ToDto());
        }

        return result.OrderByDescending(s => s.ConnectedUtc).ToList();
    }

    public List<ActiveSessionDto> GetActiveSessionDtos()
    {
        var authenticatedGroups = _sessions.Values
            .Where(s => s.IsAuthenticated)
            .GroupBy(s => $"{s.NormalizedIp}|{s.AuthenticatedUser!.ToUpperInvariant()}", StringComparer.Ordinal);

        var result = new List<ActiveSessionDto>();
        foreach (var grp in authenticatedGroups)
        {
            var ordered = grp.OrderBy(s => s.ConnectedUtc).ToList();
            var primary = ordered[0];
            var sessionKey = primary.SessionKey;

            var liveHandles = ordered
                .SelectMany(s => s.GetActiveTransfersSnapshot())
                .ToList();

            var activeCwd = ordered
                .OrderByDescending(s => s.LastActivityUtc)
                .Select(s => (s.CurrentPath, s.LastActivityUtc))
                .FirstOrDefault(x => !string.IsNullOrEmpty(x.CurrentPath) && x.CurrentPath != "/");
            if (!string.IsNullOrEmpty(activeCwd.CurrentPath))
            {
                var cwdDisplay = FtpClientSession.ToDisplayPath(activeCwd.CurrentPath);
                if (!string.IsNullOrEmpty(cwdDisplay))
                {
                    liveHandles.Add((cwdDisplay, "Browse", activeCwd.LastActivityUtc));
                }
            }

            var recent = _accessTracker.ReconcileAndSnapshot(sessionKey, liveHandles);
            var openFiles = liveHandles
                .Where(h => h.Access != "Browse")
                .Select(h => $"{h.Path} [{h.Access}]")
                .ToList();

            result.Add(new ActiveSessionDto
            {
                ClientEndPoint = primary.RemoteLabel,
                MachineName = "FTP Client",
                Username = primary.AuthenticatedUser!,
                Dialect = ordered.Any(s => s.IsEncrypted) ? "FTPS" : "FTP",
                CreationTimeUtc = primary.ConnectedUtc.UtcDateTime,
                OpenFileCount = openFiles.Count,
                OpenFiles = openFiles,
                RecentFiles = recent
            });
        }

        return result.OrderByDescending(dto => dto.CreationTimeUtc).ToList();
    }

    public bool DisconnectSessionByEndPoint(string clientEndPoint)
    {
        if (string.IsNullOrWhiteSpace(clientEndPoint)) return false;
        var target = clientEndPoint.Trim();
        string? targetNormIp = null;
        if (IPEndPoint.TryParse(target, out var ep))
        {
            targetNormIp = NormalizeIpString(ep.Address);
        }
        else if (IPAddress.TryParse(target, out var ipOnly))
        {
            targetNormIp = NormalizeIpString(ipOnly);
        }

        bool disconnected = false;
        foreach (var session in _sessions.Values.ToList())
        {
            if (string.Equals(session.RemoteLabel, target, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(targetNormIp) && string.Equals(session.NormalizedIp, targetNormIp, StringComparison.OrdinalIgnoreCase)))
            {
                _sessions.TryRemove(session.SessionId, out _);
                session.Dispose();
                disconnected = true;
            }
        }
        if (disconnected)
        {
            _accessTracker.PruneDisconnectedSessions(_sessions.Values.Select(s => s.SessionKey));
        }
        return disconnected;
    }

    public (bool Success, string Message) Start(IPAddress bindIp, int port, int passiveStart, int passiveEnd)
    {
        lock (_gate)
        {
            if (IsRunning)
            {
                return (true, $"FTP server is already running on port {Port}.");
            }

            try
            {
                _bindIp = bindIp;
                _useDualMode = bindIp.Equals(IPAddress.Any) || bindIp.Equals(IPAddress.IPv6Any);
                PassiveStart = Math.Clamp(passiveStart, 1024, 65535);
                PassiveEnd = Math.Clamp(passiveEnd, PassiveStart, 65535);
                _nextPassivePort = PassiveStart;

                _listener = _useDualMode
                    ? TcpListener.Create(port)
                    : new TcpListener(bindIp, port);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

                _cts = new CancellationTokenSource();
                IsRunning = true;
                LastError = string.Empty;
                _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));

                _logger.LogInformation("FTP/FTPS server started on {BindIp}:{Port} (Passive {PStart}-{PEnd}, DualMode={DualMode}).",
                    bindIp, Port, PassiveStart, PassiveEnd, _useDualMode);
                return (true, $"FTP server started on {bindIp}:{Port}.");
            }
            catch (Exception ex)
            {
                IsRunning = false;
                LastError = ex.Message;
                try { _listener?.Stop(); } catch { }
                _listener = null;
                _cts?.Dispose();
                _cts = null;
                _logger.LogError(ex, "Failed to start FTP server on port {Port}.", port);
                return (false, $"FTP start failed: {ex.Message}");
            }
        }
    }

    public void Stop()
    {
        Task? acceptTask;
        CancellationTokenSource? cts;
        TcpListener? listener;
        List<FtpClientSession> active;

        lock (_gate)
        {
            if (!IsRunning && _listener is null)
            {
                return;
            }

            IsRunning = false;
            cts = _cts;
            listener = _listener;
            acceptTask = _acceptLoopTask;
            _cts = null;
            _listener = null;
            _acceptLoopTask = null;
            active = _sessions.Values.ToList();
        }

        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }

        foreach (var session in active)
        {
            session.Dispose();
        }
        _sessions.Clear();

        if (acceptTask is not null)
        {
            try { acceptTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
        _inUsePassivePorts.Clear();
        cts?.Dispose();
        _logger.LogInformation("FTP/FTPS server stopped.");
    }

    public void DisconnectByIp(IPAddress address)
    {
        var normalized = BruteForceTracker.NormalizeIp(address);
        if (string.IsNullOrEmpty(normalized)) return;

        foreach (var session in _sessions.Values.ToList())
        {
            if (string.Equals(BruteForceTracker.NormalizeIp(session.RemoteIp), normalized, StringComparison.OrdinalIgnoreCase))
            {
                _sessions.TryRemove(session.SessionId, out _);
                session.Dispose();
            }
        }
        _accessTracker.PruneDisconnectedSessions(_sessions.Values.Select(s => s.SessionKey));
    }

    public void Dispose()
    {
        Stop();
        try { _tlsCert.Dispose(); } catch { }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? tcp = null;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    _logger.LogDebug(ex, "FTP accept error.");
                }
                continue;
            }

            _ = Task.Run(() => HandleClientConnectionAsync(tcp, ct), ct);
        }
    }

    private async Task HandleClientConnectionAsync(TcpClient tcp, CancellationToken ct)
    {
        var remoteEp = NormalizeEndPoint(tcp.Client.RemoteEndPoint);
        var remoteIp = remoteEp?.Address ?? IPAddress.Loopback;
        var cfg = _configProvider();
        var serverSettings = cfg.Server;

        if (serverSettings.EnableAutoBan && _bruteForceTracker.IsBanned(remoteIp, out var ban))
        {
            _logger.LogWarning("[SECURITY] Rejected FTP connection from auto-banned IP {RemoteEndPoint} (expires {Expires:HH:mm:ss} UTC)", remoteEp, ban!.ExpiresAtUtc);
            await TryRejectControlAsync(tcp, "421 Access denied. Too many failed login attempts.");
            return;
        }

        if (!IpFilterEvaluator.IsAllowed(remoteIp, serverSettings.EnableIpFilter, serverSettings.AllowedIpRules, serverSettings.BlockedIpRules))
        {
            _logger.LogWarning("[SECURITY] Blocked FTP connection from {RemoteEndPoint} (IP Access Control)", remoteEp);
            await TryRejectControlAsync(tcp, "421 Connection blocked by IP Access Control.");
            return;
        }

        int sessionId = Interlocked.Increment(ref _nextSessionId);
        using var session = new FtpClientSession(this, sessionId, tcp, remoteIp, remoteEp?.ToString() ?? remoteIp.ToString());
        _sessions[sessionId] = session;
        _logger.LogDebug("[FTP] Incoming connection from {RemoteEndPoint}", remoteEp);

        try
        {
            await session.RunAsync(ct);
        }
        finally
        {
            _sessions.TryRemove(sessionId, out _);
            _accessTracker.PruneDisconnectedSessions(_sessions.Values.Select(s => s.SessionKey));
        }
    }

    public static string NormalizeIpString(IPAddress address)
    {
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return ip.ToString();
    }

    public static IPEndPoint? NormalizeEndPoint(EndPoint? endPoint)
    {
        if (endPoint is not IPEndPoint ipEp) return null;
        var addr = ipEp.Address.IsIPv4MappedToIPv6 ? ipEp.Address.MapToIPv4() : ipEp.Address;
        return new IPEndPoint(addr, ipEp.Port);
    }

    private static async Task TryRejectControlAsync(TcpClient tcp, string line)
    {
        try
        {
            await using var stream = tcp.GetStream();
            var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
            await stream.WriteAsync(bytes);
        }
        catch { }
        finally
        {
            try { tcp.Dispose(); } catch { }
        }
    }

    private TcpListener? AllocatePassiveListener(out int chosenPort)
    {
        int start = PassiveStart;
        int end = PassiveEnd;
        int range = (end - start) + 1;

        for (int attempt = 0; attempt < range; attempt++)
        {
            int candidate = start + (Math.Abs(Interlocked.Increment(ref _nextPassivePort) - start) % range);
            try
            {
                var l = _useDualMode
                    ? TcpListener.Create(candidate)
                    : new TcpListener(_bindIp, candidate);
                l.Start(1);
                chosenPort = ((IPEndPoint)l.LocalEndpoint).Port;
                _inUsePassivePorts.TryAdd(chosenPort, 0);
                return l;
            }
            catch
            {
                // Try next port in passive range
            }
        }

        chosenPort = 0;
        return null;
    }

    private void ReleasePassivePort(int port)
    {
        if (port > 0)
        {
            _inUsePassivePorts.TryRemove(port, out _);
        }
    }

    private static X509Certificate2 CreateOrLoadSelfSignedCertificate(string? pfxPath, ILogger logger)
    {
        const string tempPfxSecret = "OpenSMB-FTPS-Internal";
        if (!string.IsNullOrWhiteSpace(pfxPath) && File.Exists(pfxPath))
        {
            try
            {
                var loaded = new X509Certificate2(pfxPath, tempPfxSecret, X509KeyStorageFlags.Exportable);
                if (loaded.NotAfter > DateTime.UtcNow.AddDays(30) && loaded.HasPrivateKey)
                {
                    return loaded;
                }
                loaded.Dispose();
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Regenerating FTPS TLS certificate because existing cache could not be loaded.");
            }
        }

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(
            "CN=OpenSMB FTPS",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") },
            critical: false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName(Environment.MachineName);
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                    {
                        san.AddIpAddress(ua.Address);
                    }
                }
            }
        }
        catch { }
        req.CertificateExtensions.Add(san.Build());

        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var pfxBytes = ephemeral.Export(X509ContentType.Pfx, tempPfxSecret);

        if (!string.IsNullOrWhiteSpace(pfxPath))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pfxPath)!);
                File.WriteAllBytes(pfxPath, pfxBytes);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not persist FTPS certificate to {Path}.", pfxPath);
            }
        }

        return new X509Certificate2(pfxBytes, tempPfxSecret, X509KeyStorageFlags.Exportable);
    }

    private bool Authenticate(string username, string password, IPAddress remoteIp, string remoteLabel, out string denyMessage)
    {
        var cfg = _configProvider();
        var user = cfg.Users.FirstOrDefault(u =>
            string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase));

        bool ok = false;
        if (user is not null && user.IsEnabled)
        {
            if (user.UseWindowsAuth)
            {
                ok = !string.IsNullOrEmpty(password) && _windowsAuthValidator(user.Username, password);
            }
            else if (!string.IsNullOrEmpty(user.Password) || !string.IsNullOrEmpty(user.ProtectedPassword))
            {
                var expected = !string.IsNullOrEmpty(user.Password)
                    ? user.Password
                    : TryUnprotect(user.ProtectedPassword);
                ok = !string.IsNullOrEmpty(expected) && ConstantTimeEquals(password, expected);
            }
        }

        if (ok)
        {
            _bruteForceTracker.RecordSuccess(remoteIp);
            _onUserAuthenticated(user!.Username);
            var normIp = BruteForceTracker.NormalizeIp(remoteIp) ?? remoteIp.ToString();
            bool alreadyLoggedInFromClient = _sessions.Values.Any(s =>
                s.IsAuthenticated &&
                string.Equals(s.NormalizedIp, normIp, StringComparison.Ordinal) &&
                string.Equals(s.AuthenticatedUser, user.Username, StringComparison.OrdinalIgnoreCase));

            if (!alreadyLoggedInFromClient)
            {
                _logger.LogInformation("[FTP] User '{User}' connected from {Ip}", user.Username, normIp);
            }
            else
            {
                _logger.LogDebug("[FTP] Additional worker channel for '{User}' from {RemoteEndPoint}", user.Username, remoteLabel);
            }
            denyMessage = string.Empty;
            return true;
        }

        var settings = cfg.Server;
        bool isAnonymousProbe = string.Equals(username, "anonymous", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(username, "ftp", StringComparison.OrdinalIgnoreCase);

        if (settings.EnableAutoBan && !isAnonymousProbe)
        {
            var (newlyBanned, attempts, expiresAtUtc) = _bruteForceTracker.RecordFailure(
                remoteIp,
                settings.AutoBanMaxAttempts,
                windowMinutes: 5,
                banDurationMinutes: settings.AutoBanDurationMinutes);

            _logger.LogWarning("[SECURITY] Failed FTP login for '{User}' from {RemoteEndPoint} ({Attempts}/{Max})",
                username, remoteLabel, attempts, settings.AutoBanMaxAttempts);

            if (newlyBanned)
            {
                var norm = BruteForceTracker.NormalizeIp(remoteIp) ?? remoteIp.ToString();
                _logger.LogWarning("[SECURITY] Auto-banned IP {Ip} for {Min}m after {Attempts} failed FTP logins (expires {Exp:HH:mm:ss} UTC).",
                    norm, settings.AutoBanDurationMinutes, attempts, expiresAtUtc);
                DisconnectByIp(remoteIp);
                denyMessage = "421 Too many failed login attempts. IP banned.";
                return false;
            }
        }
        else
        {
            _logger.LogWarning("[SECURITY] Failed FTP login for '{User}' from {RemoteEndPoint}", username, remoteLabel);
        }

        denyMessage = "530 Login incorrect.";
        return false;
    }

    private static string TryUnprotect(string protectedVal)
    {
        try { return DpapiProtector.Unprotect(protectedVal); }
        catch { return string.Empty; }
    }

    private static bool ConstantTimeEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a ?? string.Empty);
        var bb = Encoding.UTF8.GetBytes(b ?? string.Empty);
        return CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private static bool ValidateWindowsUserDefault(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            return false;
        }

        string? domain = ".";
        string acct = username;
        int slash = username.IndexOf('\\');
        if (slash > 0 && slash < username.Length - 1)
        {
            domain = username[..slash];
            acct = username[(slash + 1)..];
        }

        if (!LogonUserW(acct, domain, password, 3 /* LOGON32_LOGON_NETWORK */, 0 /* LOGON32_PROVIDER_DEFAULT */, out var token))
        {
            return false;
        }

        if (token != IntPtr.Zero)
        {
            CloseHandle(token);
        }
        return true;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUserW(
        string lpszUsername,
        string? lpszDomain,
        string lpszPassword,
        int dwLogonType,
        int dwLogonProvider,
        out IntPtr phToken);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal static string CombineVirtualPath(string cwd, string? arg)
    {
        var raw = (arg ?? string.Empty).Replace('\\', '/').Trim();
        var stack = new List<string>();

        if (!raw.StartsWith('/'))
        {
            foreach (var part in cwd.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                stack.Add(part);
            }
        }

        foreach (var part in raw.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                continue;
            }
            stack.Add(part);
        }

        return stack.Count == 0 ? "/" : "/" + string.Join('/', stack);
    }

    internal static ShareConfig? ResolveDefaultWritableShare(AppConfig config, string username, out string errorReason)
    {
        var writable = (config.Shares ?? Enumerable.Empty<ShareConfig>())
            .Where(s => s.IsEnabled &&
                        !string.IsNullOrWhiteSpace(s.LocalPath) &&
                        Directory.Exists(s.LocalPath) &&
                        ShareAccessEvaluator.IsAccessAllowed(s, username, config.Groups, needsWrite: true))
            .ToList();

        if (!string.IsNullOrWhiteSpace(config.Server?.FtpDefaultShare))
        {
            var chosen = writable.FirstOrDefault(s =>
                string.Equals(s.Name.Trim(), config.Server.FtpDefaultShare.Trim(), StringComparison.OrdinalIgnoreCase));
            if (chosen is not null)
            {
                errorReason = string.Empty;
                return chosen;
            }
        }

        if (writable.Count == 1)
        {
            errorReason = string.Empty;
            return writable[0];
        }

        errorReason = writable.Count == 0
            ? "Share not found or no writable share available."
            : "Multiple writable shares exist. Set Default FTP Folder in Settings -> Advanced, or upload under /<ShareName>.";
        return null;
    }

    internal static ResolvedPath ResolveVirtualPath(string virtualPath, AppConfig config, string username)
    {
        var normalized = string.IsNullOrWhiteSpace(virtualPath) ? "/" : virtualPath;
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return new ResolvedPath { IsValid = true, IsVirtualRoot = true, VirtualPath = "/" };
        }

        var firstSegment = segments[0];
        var share = config.Shares.FirstOrDefault(s =>
            s.IsEnabled && string.Equals(s.Name.Trim(), firstSegment, StringComparison.OrdinalIgnoreCase));
        IEnumerable<string> subSegments;

        if (share is not null)
        {
            subSegments = segments.Skip(1);
        }
        else
        {
            // Direct camera/device access in "/" (e.g. Hikvision MKD/STOR with File Path disabled):
            // route into configured FtpDefaultShare, or automatically into the sole writable share.
            share = ResolveDefaultWritableShare(config, username, out var fallbackError);
            if (share is null)
            {
                return new ResolvedPath { IsValid = false, ErrorMessage = fallbackError };
            }
            subSegments = segments;
        }

        if (!ShareAccessEvaluator.IsAccessAllowed(share, username, config.Groups, needsWrite: false))
        {
            return new ResolvedPath { IsValid = false, ErrorMessage = "Permission denied." };
        }

        if (string.IsNullOrWhiteSpace(share.LocalPath) || !Directory.Exists(share.LocalPath))
        {
            return new ResolvedPath { IsValid = false, ErrorMessage = "Host share folder missing." };
        }

        var shareRootFull = Path.GetFullPath(share.LocalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var relParts = subSegments.ToArray();
        var combined = relParts.Length == 0
            ? shareRootFull
            : Path.GetFullPath(Path.Combine(new[] { shareRootFull }.Concat(relParts).ToArray()));

        var sharePrefix = shareRootFull + Path.DirectorySeparatorChar;
        if (!string.Equals(combined, shareRootFull, StringComparison.OrdinalIgnoreCase) &&
            !combined.StartsWith(sharePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return new ResolvedPath { IsValid = false, ErrorMessage = "Invalid path." };
        }

        bool canWrite = ShareAccessEvaluator.IsAccessAllowed(share, username, config.Groups, needsWrite: true);
        return new ResolvedPath
        {
            IsValid = true,
            IsVirtualRoot = false,
            VirtualPath = "/" + share.Name.Trim() + (relParts.Length > 0 ? "/" + string.Join('/', relParts) : string.Empty),
            Share = share,
            LocalPath = combined,
            CanWrite = canWrite
        };
    }

    internal readonly record struct ResolvedPath
    {
        public bool IsValid { get; init; }
        public bool IsVirtualRoot { get; init; }
        public string VirtualPath { get; init; }
        public ShareConfig? Share { get; init; }
        public string? LocalPath { get; init; }
        public bool CanWrite { get; init; }
        public string ErrorMessage { get; init; }
    }

    private sealed class FtpClientSession : IDisposable
    {
        private readonly OpenFtpServer _server;
        private readonly int _sessionId;
        private readonly TcpClient _controlClient;
        private readonly NetworkStream _controlStream;
        private readonly string _remoteLabel;
        private readonly DateTimeOffset _connectedUtc = DateTimeOffset.UtcNow;

        private StreamReader _reader;
        private StreamWriter _writer;
        private SslStream? _controlSslStream;
        private bool _isEncryptedControl;
        private bool _protectDataChannel;

        private string? _pendingUsername;
        private string? _authenticatedUser;
        private string _cwd = "/";
        private string _renameFromLocalPath = string.Empty;
        private string _renameFromVirtualPath = string.Empty;
        private long _restartOffset;
        private TcpListener? _passiveListener;
        private int _passivePort;
        private IPEndPoint? _activeEndpoint;
        private int _disposed;
        private readonly ConcurrentDictionary<int, (string Path, string Access, DateTimeOffset OpenedUtc)> _activeTransfers = new();
        private int _nextTransferId;

        public IPAddress RemoteIp { get; }
        public int SessionId => _sessionId;
        public string RemoteLabel => _remoteLabel;
        public string NormalizedIp { get; }
        public bool IsAuthenticated => !string.IsNullOrEmpty(_authenticatedUser);
        public string? AuthenticatedUser => _authenticatedUser;
        public bool IsEncrypted => _isEncryptedControl;
        public string CurrentPath => _cwd;
        public DateTimeOffset ConnectedUtc => _connectedUtc;
        public DateTimeOffset LastActivityUtc { get; private set; } = DateTimeOffset.UtcNow;

        public string SessionKey => string.IsNullOrEmpty(_authenticatedUser)
            ? $"FTP|{_sessionId}|{NormalizedIp}"
            : $"FTP|{NormalizedIp}|{_authenticatedUser.ToUpperInvariant()}";

        public FtpClientSession(OpenFtpServer server, int sessionId, TcpClient client, IPAddress remoteIp, string remoteLabel)
        {
            _server = server;
            _sessionId = sessionId;
            _controlClient = client;
            RemoteIp = remoteIp;
            NormalizedIp = NormalizeIpString(remoteIp);
            _remoteLabel = remoteLabel;
            _controlStream = client.GetStream();
            _reader = new StreamReader(_controlStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            _writer = new StreamWriter(_controlStream, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
        }

        public List<(string Path, string Access, DateTimeOffset OpenedUtc)> GetActiveTransfersSnapshot() =>
            _activeTransfers.Values.ToList();

        internal static string ToDisplayPath(string virtualPath)
        {
            var trimmed = (virtualPath ?? string.Empty).Replace('/', '\\').TrimStart('\\');
            return string.IsNullOrEmpty(trimmed) ? string.Empty : "\\" + trimmed;
        }

        public FtpSessionDto ToDto() => new()
        {
            SessionId = _sessionId,
            ClientEndPoint = _remoteLabel,
            Username = string.IsNullOrEmpty(_authenticatedUser) ? "(Authenticating)" : _authenticatedUser,
            ProtocolLabel = _isEncryptedControl ? "FTPS" : "FTP",
            CurrentPath = _cwd,
            ConnectedUtc = _connectedUtc
        };

        public async Task RunAsync(CancellationToken ct)
        {
            try
            {
                await SendAsync("220 OpenSMB FTP/FTPS Server Ready");

                while (!ct.IsCancellationRequested && _disposed == 0)
                {
                    var line = await _reader.ReadLineAsync(ct);
                    if (line is null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    int sp = line.IndexOf(' ');
                    var cmd = (sp < 0 ? line : line[..sp]).Trim().ToUpperInvariant();
                    var arg = sp < 0 ? string.Empty : line[(sp + 1)..];

                    bool keepOpen = await DispatchCommandAsync(cmd, arg, ct);
                    if (!keepOpen) break;
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (AuthenticationException ex)
            {
                _server._logger.LogWarning("[FTP] Session #{Id} TLS handshake failed: {Message}", _sessionId, ex.Message);
            }
            catch (Exception ex)
            {
                _server._logger.LogDebug(ex, "[FTP] Session #{Id} error.", _sessionId);
            }
            finally
            {
                DisposeDataEndpoints();
            }
        }

        private Task SendAsync(string line) => _writer.WriteLineAsync(line);

        private async Task<bool> HandleAuthTlsAsync(string mechanism, CancellationToken ct)
        {
            var mech = mechanism.Trim().ToUpperInvariant();
            if (mech is not ("TLS" or "TLS-C" or "SSL"))
            {
                await SendAsync("504 Unrecognized AUTH mechanism. Use AUTH TLS.");
                return true;
            }

            if (_isEncryptedControl)
            {
                await SendAsync("503 TLS encryption is already active.");
                return true;
            }

            await SendAsync("234 Proceed with TLS negotiation.");
            await _writer.FlushAsync(ct);

            var ssl = new SslStream(_controlStream, leaveInnerStreamOpen: true);
            await ssl.AuthenticateAsServerAsync(
                _server._tlsCert,
                clientCertificateRequired: false,
                enabledSslProtocols: SslProtocols.Tls12 | SslProtocols.Tls13,
                checkCertificateRevocation: false);

            _controlSslStream = ssl;
            _reader = new StreamReader(ssl, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            _writer = new StreamWriter(ssl, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
            _isEncryptedControl = true;
            _server._logger.LogDebug("[FTP] Session #{Id} upgraded control channel to FTPS (TLS {Protocol})", _sessionId, ssl.SslProtocol);
            return true;
        }

        private async Task<bool> DispatchCommandAsync(string cmd, string arg, CancellationToken ct)
        {
            switch (cmd)
            {
                case "AUTH":
                    return await HandleAuthTlsAsync(arg, ct);

                case "PBSZ":
                    await SendAsync(_isEncryptedControl ? "200 PBSZ=0 successful." : "503 Send AUTH TLS first.");
                    return true;

                case "PROT":
                {
                    if (!_isEncryptedControl)
                    {
                        await SendAsync("503 Send AUTH TLS first.");
                        return true;
                    }
                    var level = arg.Trim().ToUpperInvariant();
                    if (level == "P")
                    {
                        _protectDataChannel = true;
                        await SendAsync("200 Protection level set to Private.");
                    }
                    else if (level == "C")
                    {
                        _protectDataChannel = false;
                        await SendAsync("200 Protection level set to Clear.");
                    }
                    else
                    {
                        await SendAsync("536 Unsupported protection level. Use P or C.");
                    }
                    return true;
                }

                case "CCC":
                    await SendAsync("533 Clear command channel not permitted.");
                    return true;

                case "USER":
                    if (_server._configProvider().Server.RequireFtps && !_isEncryptedControl)
                    {
                        await SendAsync("534 Encryption required. Connect using FTPS (AUTH TLS).");
                        return true;
                    }
                    _pendingUsername = arg.Trim();
                    _authenticatedUser = null;
                    await SendAsync("331 Password required.");
                    return true;

                case "PASS":
                    if (string.IsNullOrWhiteSpace(_pendingUsername))
                    {
                        await SendAsync("503 Login with USER first.");
                        return true;
                    }
                    if (_server.Authenticate(_pendingUsername, arg, RemoteIp, _remoteLabel, out var denyMsg))
                    {
                        var matched = _server._configProvider().Users.FirstOrDefault(u =>
                            string.Equals(u.Username, _pendingUsername, StringComparison.OrdinalIgnoreCase));
                        _authenticatedUser = matched?.Username ?? _pendingUsername;
                        _cwd = "/";
                        await SendAsync("230 Login successful.");
                        return true;
                    }
                    await SendAsync(denyMsg);
                    return !denyMsg.StartsWith("421", StringComparison.Ordinal);

                case "SYST":
                    await SendAsync("215 UNIX Type: L8");
                    return true;

                case "CLNT":
                    await SendAsync("200 Noted.");
                    return true;

                case "ALLO":
                    await SendAsync("202 No storage allocation necessary.");
                    return true;

                case "STAT":
                    await SendAsync("211 OpenSMB FTP/FTPS server status OK.");
                    return true;

                case "HELP":
                    await SendAsync("214 Supported commands: AUTH PBSZ PROT USER PASS SYST FEAT OPTS PWD CWD CDUP LIST NLST MLSD RETR STOR PASV EPSV PORT EPRT SIZE MDTM QUIT");
                    return true;

                case "FEAT":
                    await SendAsync("211-Features:");
                    await SendAsync(" AUTH TLS");
                    await SendAsync(" PBSZ");
                    await SendAsync(" PROT");
                    await SendAsync(" UTF8");
                    await SendAsync(" SIZE");
                    await SendAsync(" MDTM");
                    await SendAsync(" REST STREAM");
                    await SendAsync(" MLST type*;size*;modify*;");
                    await SendAsync(" MLSD");
                    await SendAsync(" PASV");
                    await SendAsync(" EPSV");
                    await SendAsync("211 End");
                    return true;

                case "OPTS":
                    if (arg.Contains("UTF8", StringComparison.OrdinalIgnoreCase))
                        await SendAsync("200 Always in UTF8 mode.");
                    else if (arg.Contains("MLST", StringComparison.OrdinalIgnoreCase))
                        await SendAsync("200 MLST options accepted.");
                    else
                        await SendAsync("501 Option not understood.");
                    return true;

                case "NOOP":
                    await SendAsync("200 NOOP ok.");
                    return true;

                case "QUIT":
                    await SendAsync("221 Goodbye.");
                    return false;

                case "ABOR":
                    DisposeDataEndpoints();
                    await SendAsync("226 Abort successful.");
                    return true;
            }

            if (string.IsNullOrEmpty(_authenticatedUser))
            {
                await SendAsync("530 Please login with USER and PASS.");
                return true;
            }

            switch (cmd)
            {
                case "PWD":
                case "XPWD":
                    await SendAsync($"257 \"{_cwd}\" is current directory.");
                    return true;

                case "TYPE":
                    await SendAsync($"200 Type set to {(arg.Trim().StartsWith("I", StringComparison.OrdinalIgnoreCase) ? "I" : "A")}.");
                    return true;

                case "MODE":
                    await SendAsync("200 Mode set to S.");
                    return true;

                case "STRU":
                    await SendAsync("200 Structure set to F.");
                    return true;

                case "CWD":
                case "XCWD":
                    await HandleCwdAsync(CombineVirtualPath(_cwd, arg));
                    return true;

                case "CDUP":
                case "XCUP":
                    await HandleCwdAsync(CombineVirtualPath(_cwd, ".."));
                    return true;

                case "PASV":
                    await HandlePasvAsync(extended: false);
                    return true;

                case "EPSV":
                    await HandlePasvAsync(extended: true);
                    return true;

                case "PORT":
                    await HandlePortAsync(arg);
                    return true;

                case "EPRT":
                    await HandleEprtAsync(arg);
                    return true;

                case "REST":
                    if (long.TryParse(arg.Trim(), out var off) && off >= 0)
                    {
                        _restartOffset = off;
                        await SendAsync($"350 Restarting at {off}.");
                    }
                    else
                    {
                        await SendAsync("501 Invalid REST offset.");
                    }
                    return true;

                case "SIZE":
                    await HandleSizeAsync(arg);
                    return true;

                case "MDTM":
                    await HandleMdtmAsync(arg);
                    return true;

                case "MLST":
                    await HandleMlstAsync(arg);
                    return true;

                case "LIST":
                case "NLST":
                case "MLSD":
                    await HandleListAsync(cmd, arg, ct);
                    return true;

                case "RETR":
                    await HandleRetrAsync(arg, ct);
                    return true;

                case "STOR":
                case "APPE":
                    await HandleStorAsync(arg, append: cmd == "APPE", ct);
                    return true;

                case "DELE":
                    await HandleDeleteFileAsync(arg);
                    return true;

                case "MKD":
                case "XMKD":
                    await HandleCreateDirAsync(arg);
                    return true;

                case "RMD":
                case "XRMD":
                    await HandleRemoveDirAsync(arg);
                    return true;

                case "RNFR":
                    await HandleRenameFromAsync(arg);
                    return true;

                case "RNTO":
                    await HandleRenameToAsync(arg);
                    return true;

                default:
                    await SendAsync($"502 Command '{cmd}' not implemented.");
                    return true;
            }
        }

        private async Task HandleCwdAsync(string targetVirtual)
        {
            var cfg = _server._configProvider();
            var resolved = ResolveVirtualPath(targetVirtual, cfg, _authenticatedUser!);
            if (!resolved.IsValid)
            {
                await SendAsync($"550 {resolved.ErrorMessage}");
                return;
            }

            if (IsProtectedTrashTarget(resolved) || (!resolved.IsVirtualRoot && !Directory.Exists(resolved.LocalPath)))
            {
                await SendAsync("550 Directory not found.");
                return;
            }

            _cwd = resolved.VirtualPath;
            LastActivityUtc = DateTimeOffset.UtcNow;
            await SendAsync($"250 Directory changed to \"{_cwd}\".");
        }

        private async Task HandlePasvAsync(bool extended)
        {
            DisposeDataEndpoints();
            _passiveListener = _server.AllocatePassiveListener(out int port);
            _passivePort = port;
            if (_passiveListener is null)
            {
                await SendAsync("425 Can't open passive data port.");
                return;
            }

            if (extended)
            {
                await SendAsync($"229 Entering Extended Passive Mode (|||{port}|).");
                return;
            }

            var localIp = (_controlClient.Client.LocalEndPoint as IPEndPoint)?.Address ?? IPAddress.Loopback;
            if (localIp.IsIPv4MappedToIPv6) localIp = localIp.MapToIPv4();
            if (localIp.AddressFamily != AddressFamily.InterNetwork) localIp = IPAddress.Loopback;

            var b = localIp.GetAddressBytes();
            await SendAsync($"227 Entering Passive Mode ({b[0]},{b[1]},{b[2]},{b[3]},{port >> 8},{port & 0xFF}).");
        }

        private async Task HandlePortAsync(string arg)
        {
            DisposeDataEndpoints();
            var parts = arg.Trim().Split(',');
            if (parts.Length != 6 ||
                !byte.TryParse(parts[0], out byte a0) ||
                !byte.TryParse(parts[1], out byte a1) ||
                !byte.TryParse(parts[2], out byte a2) ||
                !byte.TryParse(parts[3], out byte a3) ||
                !byte.TryParse(parts[4], out byte p1) ||
                !byte.TryParse(parts[5], out byte p2))
            {
                await SendAsync("501 Syntax error in PORT.");
                return;
            }

            var ip = new IPAddress(new[] { a0, a1, a2, a3 });
            var remoteV4 = RemoteIp.IsIPv4MappedToIPv6 ? RemoteIp.MapToIPv4() : RemoteIp;
            if (!ip.Equals(remoteV4))
            {
                await SendAsync("504 PORT target IP must match control connection.");
                return;
            }

            int port = (p1 << 8) | p2;
            if (port < 1024)
            {
                await SendAsync("504 Invalid PORT number.");
                return;
            }

            _activeEndpoint = new IPEndPoint(ip, port);
            await SendAsync("200 PORT command successful.");
        }

        private async Task HandleEprtAsync(string arg)
        {
            DisposeDataEndpoints();
            var trimmed = arg.Trim();
            if (trimmed.Length < 5)
            {
                await SendAsync("501 Syntax error in EPRT.");
                return;
            }

            char delim = trimmed[0];
            var parts = trimmed.Split(delim);
            if (parts.Length < 4 || !IPAddress.TryParse(parts[2], out var ip) || !int.TryParse(parts[3], out int port) || port < 1024)
            {
                await SendAsync("501 Syntax error in EPRT.");
                return;
            }

            var normTarget = BruteForceTracker.NormalizeIp(ip);
            var normRemote = BruteForceTracker.NormalizeIp(RemoteIp);
            if (!string.Equals(normTarget, normRemote, StringComparison.OrdinalIgnoreCase))
            {
                await SendAsync("504 EPRT target IP must match control connection.");
                return;
            }

            _activeEndpoint = new IPEndPoint(ip, port);
            await SendAsync("200 EPRT command successful.");
        }

        private async Task<(TcpClient? Client, int PassivePort)> OpenDataClientAsync(CancellationToken ct)
        {
            int boundPort = _passivePort;
            try
            {
                if (_passiveListener is not null)
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
                    var accepted = await _passiveListener.AcceptTcpClientAsync(timeoutCts.Token);
                    // Keep passive port marked in-use until the data transfer socket completes
                    _passivePort = 0;
                    return (accepted, boundPort);
                }

                if (_activeEndpoint is not null)
                {
                    var client = new TcpClient();
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
                    await client.ConnectAsync(_activeEndpoint.Address, _activeEndpoint.Port, timeoutCts.Token);
                    return (client, 0);
                }
            }
            catch
            {
                _server.ReleasePassivePort(boundPort);
                _passivePort = 0;
                return (null, 0);
            }
            finally
            {
                try { _passiveListener?.Stop(); } catch { }
                _passiveListener = null;
                _activeEndpoint = null;
            }

            return (null, 0);
        }

        private async Task<Stream> WrapDataStreamAsync(TcpClient dataClient, CancellationToken ct)
        {
            var raw = dataClient.GetStream();
            if (!_protectDataChannel)
            {
                return raw;
            }

            var ssl = new SslStream(raw, leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(
                _server._tlsCert,
                clientCertificateRequired: false,
                enabledSslProtocols: SslProtocols.Tls12 | SslProtocols.Tls13,
                checkCertificateRevocation: false);
            return ssl;
        }

        private async Task HandleSizeAsync(string arg)
        {
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), _server._configProvider(), _authenticatedUser!);
            if (!resolved.IsValid || resolved.IsVirtualRoot || IsProtectedTrashTarget(resolved) || !File.Exists(resolved.LocalPath))
            {
                await SendAsync("550 File not found.");
                return;
            }

            await SendAsync($"213 {new FileInfo(resolved.LocalPath!).Length}");
        }

        private async Task HandleMdtmAsync(string arg)
        {
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), _server._configProvider(), _authenticatedUser!);
            if (!resolved.IsValid || resolved.IsVirtualRoot || IsProtectedTrashTarget(resolved) || !File.Exists(resolved.LocalPath))
            {
                await SendAsync("550 File not found.");
                return;
            }

            await SendAsync($"213 {File.GetLastWriteTimeUtc(resolved.LocalPath!):yyyyMMddHHmmss}");
        }

        private async Task HandleMlstAsync(string arg)
        {
            var cfg = _server._configProvider();
            var target = string.IsNullOrWhiteSpace(arg) ? _cwd : CombineVirtualPath(_cwd, arg);
            var resolved = ResolveVirtualPath(target, cfg, _authenticatedUser!);
            if (!resolved.IsValid || IsProtectedTrashTarget(resolved))
            {
                await SendAsync("550 Path not found.");
                return;
            }

            if (resolved.IsVirtualRoot)
            {
                await SendAsync("250-Listing /");
                await SendAsync($" type=dir;modify={DateTime.UtcNow:yyyyMMddHHmmss}; /");
                await SendAsync("250 End");
                return;
            }

            if (Directory.Exists(resolved.LocalPath))
            {
                var di = new DirectoryInfo(resolved.LocalPath!);
                await SendAsync($"250-Listing {resolved.VirtualPath}");
                await SendAsync($" type=dir;modify={di.LastWriteTimeUtc:yyyyMMddHHmmss}; {resolved.VirtualPath}");
                await SendAsync("250 End");
                return;
            }

            if (File.Exists(resolved.LocalPath))
            {
                var fi = new FileInfo(resolved.LocalPath!);
                await SendAsync($"250-Listing {resolved.VirtualPath}");
                await SendAsync($" type=file;size={fi.Length};modify={fi.LastWriteTimeUtc:yyyyMMddHHmmss}; {resolved.VirtualPath}");
                await SendAsync("250 End");
                return;
            }

            await SendAsync("550 Path not found.");
        }

        private async Task HandleListAsync(string cmd, string arg, CancellationToken ct)
        {
            // Ignore common LIST flags like -la or -a
            var cleanArg = arg.Trim();
            if (cleanArg.StartsWith('-'))
            {
                int sp = cleanArg.IndexOf(' ');
                cleanArg = sp >= 0 ? cleanArg[(sp + 1)..].Trim() : string.Empty;
            }

            var cfg = _server._configProvider();
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, cleanArg), cfg, _authenticatedUser!);
            if (!resolved.IsValid || IsProtectedTrashTarget(resolved))
            {
                await SendAsync(resolved.IsValid ? "550 Path not found." : $"550 {resolved.ErrorMessage}");
                return;
            }

            await SendAsync("150 Opening ASCII mode data connection for file list.");
            var (dataClient, usedPort) = await OpenDataClientAsync(ct);
            try
            {
                using (dataClient)
                {
                    if (dataClient is null)
                    {
                        await SendAsync("425 Use PASV or PORT first.");
                        return;
                    }

                    var sb = new StringBuilder();
                    if (resolved.IsVirtualRoot)
                    {
                        foreach (var share in cfg.Shares.Where(s =>
                            s.IsEnabled &&
                            !string.IsNullOrWhiteSpace(s.LocalPath) &&
                            Directory.Exists(s.LocalPath) &&
                            ShareAccessEvaluator.IsAccessAllowed(s, _authenticatedUser!, cfg.Groups, needsWrite: false)))
                        {
                            var name = share.Name.Trim();
                            var mtime = Directory.GetLastWriteTimeUtc(share.LocalPath);
                            AppendEntryLine(sb, cmd, name, isDir: true, size: 0, mtime);
                        }
                    }
                    else if (Directory.Exists(resolved.LocalPath))
                    {
                        var dir = new DirectoryInfo(resolved.LocalPath!);
                        bool hideTrash = resolved.Share?.EnableRecycleBin == true;
                        foreach (var sub in dir.EnumerateDirectories())
                        {
                            if (hideTrash && string.Equals(sub.Name, ShareStorageService.TrashFolderName, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            AppendEntryLine(sb, cmd, sub.Name, isDir: true, size: 0, sub.LastWriteTimeUtc);
                        }
                        foreach (var file in dir.EnumerateFiles())
                        {
                            AppendEntryLine(sb, cmd, file.Name, isDir: false, size: file.Length, file.LastWriteTimeUtc);
                        }
                    }
                    else if (File.Exists(resolved.LocalPath))
                    {
                        var file = new FileInfo(resolved.LocalPath!);
                        AppendEntryLine(sb, cmd, file.Name, isDir: false, size: file.Length, file.LastWriteTimeUtc);
                    }

                    await using var dataStream = await WrapDataStreamAsync(dataClient, ct);
                    var payload = Encoding.UTF8.GetBytes(sb.ToString());
                    await dataStream.WriteAsync(payload, ct);
                    await dataStream.FlushAsync(ct);
                }
            }
            finally
            {
                _server.ReleasePassivePort(usedPort);
            }

            _server._onUserAuthenticated(_authenticatedUser!);
            LastActivityUtc = DateTimeOffset.UtcNow;
            await SendAsync("226 Transfer complete.");
        }

        private static void AppendEntryLine(StringBuilder sb, string cmd, string name, bool isDir, long size, DateTime modifiedUtc)
        {
            if (cmd == "NLST")
            {
                sb.Append(name).Append("\r\n");
                return;
            }

            if (cmd == "MLSD")
            {
                sb.Append(isDir
                    ? $"type=dir;modify={modifiedUtc:yyyyMMddHHmmss}; {name}\r\n"
                    : $"type=file;size={size};modify={modifiedUtc:yyyyMMddHHmmss}; {name}\r\n");
                return;
            }

            var perms = isDir ? "drwxr-xr-x" : "-rw-r--r--";
            var dateStr = (DateTime.UtcNow - modifiedUtc).TotalDays > 180
                ? modifiedUtc.ToString("MMM dd  yyyy", CultureInfo.InvariantCulture)
                : modifiedUtc.ToString("MMM dd HH:mm", CultureInfo.InvariantCulture);
            sb.AppendFormat(CultureInfo.InvariantCulture, "{0} 1 opensmb opensmb {1,12} {2} {3}\r\n", perms, isDir ? 0 : size, dateStr, name);
        }

        private async Task HandleRetrAsync(string arg, CancellationToken ct)
        {
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), _server._configProvider(), _authenticatedUser!);
            if (!resolved.IsValid || resolved.IsVirtualRoot || IsProtectedTrashTarget(resolved) || !File.Exists(resolved.LocalPath))
            {
                await SendAsync("550 File not found or access denied.");
                return;
            }

            long offset = _restartOffset;
            _restartOffset = 0;

            var displayPath = ToDisplayPath(resolved.VirtualPath);
            int transferId = Interlocked.Increment(ref _nextTransferId);
            _activeTransfers[transferId] = (displayPath, "Read", DateTimeOffset.UtcNow);

            await SendAsync("150 Opening binary mode data connection for download.");
            var (dataClient, usedPort) = await OpenDataClientAsync(ct);
            try
            {
                using (dataClient)
                {
                    if (dataClient is null)
                    {
                        await SendAsync("425 Can't open data connection.");
                        return;
                    }

                    await using var file = new FileStream(resolved.LocalPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
                    if (offset > 0 && offset < file.Length)
                    {
                        file.Seek(offset, SeekOrigin.Begin);
                    }

                    await using var dataStream = await WrapDataStreamAsync(dataClient, ct);
                    var buffer = new byte[65536];
                    int read;
                    while ((read = await file.ReadAsync(buffer, ct)) > 0)
                    {
                        await dataStream.WriteAsync(buffer.AsMemory(0, read), ct);
                        _server._transferStats.AddRead(read);
                        _server._onTransferActivity?.Invoke();
                    }
                    await dataStream.FlushAsync(ct);
                }

                _server._onUserAuthenticated(_authenticatedUser!);
                LastActivityUtc = DateTimeOffset.UtcNow;
                _server._accessTracker.RecordImmediateAccess(SessionKey, displayPath, "Read");
                _server._logger.LogDebug("[FILE] [{Proto}] Read {DisplayPath} by {User}", _isEncryptedControl ? "FTPS" : "FTP", displayPath, _authenticatedUser);
                await SendAsync("226 Transfer complete.");
            }
            catch (Exception ex)
            {
                _server._logger.LogWarning(ex, "[FTP] Download failed for {Path}", resolved.VirtualPath);
                await SendAsync("426 Connection closed; transfer aborted.");
            }
            finally
            {
                _activeTransfers.TryRemove(transferId, out _);
                _server.ReleasePassivePort(usedPort);
            }
        }

        private async Task HandleStorAsync(string arg, bool append, CancellationToken ct)
        {
            var cfg = _server._configProvider();
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), cfg, _authenticatedUser!);
            if (!resolved.IsValid || resolved.IsVirtualRoot)
            {
                var err = string.IsNullOrWhiteSpace(resolved.ErrorMessage) ? "Invalid share or target path." : resolved.ErrorMessage;
                _server._logger.LogWarning("[FILE] [FTP] Upload rejected for '{Path}' (user {User}): {Reason}", arg, _authenticatedUser, err);
                await SendAsync($"550 {err}");
                return;
            }

            if (!resolved.CanWrite)
            {
                await SendAsync("550 Permission denied (Read-Only access).");
                return;
            }

            if (IsProtectedTrashTarget(resolved))
            {
                await SendAsync("550 Access denied: _Trash cannot be modified remotely.");
                return;
            }

            if (cfg.Server.MinFreeDiskGb > 0 && IsLowDisk(resolved.Share!.LocalPath, cfg.Server.MinFreeDiskGb))
            {
                await SendAsync("552 Requested file action aborted. Insufficient storage space on host drive.");
                return;
            }

            if (resolved.Share!.QuotaGb > 0 && _server._storageService is not null)
            {
                long maxQuota = resolved.Share.QuotaGb * 1024L * 1024L * 1024L;
                if (_server._storageService.GetUsedBytes(resolved.Share.Name) >= maxQuota)
                {
                    await SendAsync("552 Requested file action aborted. Share folder quota exceeded.");
                    return;
                }
            }

            var parentDir = Path.GetDirectoryName(resolved.LocalPath!);
            if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
            {
                await SendAsync("550 Target directory does not exist.");
                return;
            }

            long offset = _restartOffset;
            _restartOffset = 0;

            var displayPath = ToDisplayPath(resolved.VirtualPath);
            int transferId = Interlocked.Increment(ref _nextTransferId);
            _activeTransfers[transferId] = (displayPath, "Write", DateTimeOffset.UtcNow);

            await SendAsync("150 Ok to send data.");
            var (dataClient, usedPort) = await OpenDataClientAsync(ct);
            try
            {
                using (dataClient)
                {
                    if (dataClient is null)
                    {
                        await SendAsync("425 Can't open data connection.");
                        return;
                    }

                    var mode = append ? FileMode.OpenOrCreate : (offset > 0 ? FileMode.OpenOrCreate : FileMode.Create);
                    await using var file = new FileStream(resolved.LocalPath!, mode, FileAccess.Write, FileShare.Read, 65536, useAsync: true);
                    if (append)
                    {
                        file.Seek(0, SeekOrigin.End);
                    }
                    else if (offset > 0)
                    {
                        file.Seek(offset, SeekOrigin.Begin);
                    }

                    await using var dataStream = await WrapDataStreamAsync(dataClient, ct);
                    var buffer = new byte[65536];
                    int read;
                    while ((read = await dataStream.ReadAsync(buffer, ct)) > 0)
                    {
                        if (resolved.Share!.QuotaGb > 0 && _server._storageService is not null)
                        {
                            long maxQuota = resolved.Share.QuotaGb * 1024L * 1024L * 1024L;
                            if (_server._storageService.GetUsedBytes(resolved.Share.Name) + read > maxQuota)
                            {
                                throw new IOException("Share folder quota exceeded.");
                            }
                        }

                        await file.WriteAsync(buffer.AsMemory(0, read), ct);
                        _server._transferStats.AddWritten(read);
                        _server._storageService?.AddBytesDelta(resolved.Share!.Name, read);
                        _server._onTransferActivity?.Invoke();
                    }
                }

                _server._onUserAuthenticated(_authenticatedUser!);
                LastActivityUtc = DateTimeOffset.UtcNow;
                _server._accessTracker.RecordImmediateAccess(SessionKey, displayPath, "Write");
                _server._logger.LogInformation("[FILE] [{Proto}] FILE_CREATED {DisplayPath} by {User}", _isEncryptedControl ? "FTPS" : "FTP", displayPath, _authenticatedUser);
                await SendAsync("226 Transfer complete.");
            }
            catch (Exception ex)
            {
                _server._logger.LogWarning(ex, "[FTP] Upload failed for {Path}", resolved.VirtualPath);
                await SendAsync("451 Error writing file to disk.");
            }
            finally
            {
                _activeTransfers.TryRemove(transferId, out _);
                _server.ReleasePassivePort(usedPort);
            }
        }

        private static bool IsLowDisk(string sharePath, int minFreeGb)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(sharePath));
                if (string.IsNullOrEmpty(root)) return false;
                var freeBytes = new DriveInfo(root).AvailableFreeSpace;
                return freeBytes < minFreeGb * 1024L * 1024L * 1024L;
            }
            catch
            {
                return false;
            }
        }

        private static string GetShareRelativePath(string virtualPath)
        {
            var relPath = (virtualPath ?? string.Empty).TrimStart('/');
            int slash = relPath.IndexOf('/');
            return slash >= 0 ? relPath[(slash + 1)..] : string.Empty;
        }

        private static bool IsProtectedTrashTarget(ResolvedPath resolved) =>
            resolved.Share is not null &&
            resolved.Share.EnableRecycleBin &&
            ShareStorageService.IsInsideTrash(GetShareRelativePath(resolved.VirtualPath));

        private async Task HandleDeleteFileAsync(string arg)
        {
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), _server._configProvider(), _authenticatedUser!);
            if (!resolved.IsValid || resolved.IsVirtualRoot || !resolved.CanWrite)
            {
                await SendAsync("550 Permission denied.");
                return;
            }

            if (IsProtectedTrashTarget(resolved))
            {
                await SendAsync("550 Access denied: _Trash files can only be deleted on the host PC.");
                return;
            }

            if (!File.Exists(resolved.LocalPath))
            {
                await SendAsync("550 File not found.");
                return;
            }

            long deletedLen = 0;
            try { deletedLen = new FileInfo(resolved.LocalPath!).Length; } catch { }

            if (resolved.Share!.EnableRecycleBin && _server._storageService is not null)
            {
                var shareRel = GetShareRelativePath(resolved.VirtualPath);
                if (_server._storageService.TryMoveFileToTrash(resolved.Share.LocalPath, shareRel, out var trashRel))
                {
                    if (deletedLen > 0) _server._storageService.AddBytesDelta(resolved.Share.Name, -deletedLen);
                    _server._onUserAuthenticated(_authenticatedUser!);
                    LastActivityUtc = DateTimeOffset.UtcNow;
                    var disp = ToDisplayPath(resolved.VirtualPath);
                    _server._accessTracker.RecordImmediateAccess(SessionKey, disp, "Delete");
                    _server._logger.LogInformation("[TRASH] [{Proto}] Moved {DisplayPath} -> \\{Share}\\{TrashRel} by {User}",
                        _isEncryptedControl ? "FTPS" : "FTP", disp, resolved.Share.Name, trashRel, _authenticatedUser);
                    await SendAsync("250 File moved to _Trash.");
                    return;
                }
            }

            File.Delete(resolved.LocalPath!);
            if (deletedLen > 0) _server._storageService?.AddBytesDelta(resolved.Share.Name, -deletedLen);
            _server._onUserAuthenticated(_authenticatedUser!);
            LastActivityUtc = DateTimeOffset.UtcNow;
            var delDisplay = ToDisplayPath(resolved.VirtualPath);
            _server._accessTracker.RecordImmediateAccess(SessionKey, delDisplay, "Delete");
            _server._logger.LogInformation("[FILE] [{Proto}] Deleted {DisplayPath} by {User}", _isEncryptedControl ? "FTPS" : "FTP", delDisplay, _authenticatedUser);
            await SendAsync("250 File deleted.");
        }

        private async Task HandleCreateDirAsync(string arg)
        {
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), _server._configProvider(), _authenticatedUser!);
            if (!resolved.IsValid || resolved.IsVirtualRoot || !resolved.CanWrite)
            {
                var err = !resolved.CanWrite && resolved.IsValid ? "Permission denied." :
                    (string.IsNullOrWhiteSpace(resolved.ErrorMessage) ? "Permission denied." : resolved.ErrorMessage);
                _server._logger.LogWarning("[FILE] [FTP] Create folder rejected for '{Arg}' (user {User}): {Reason}", arg, _authenticatedUser, err);
                await SendAsync($"550 {err}");
                return;
            }

            if (IsProtectedTrashTarget(resolved))
            {
                await SendAsync("550 Access denied: _Trash cannot be modified remotely.");
                return;
            }

            if (Directory.Exists(resolved.LocalPath))
            {
                await SendAsync("550 Directory already exists.");
                return;
            }

            Directory.CreateDirectory(resolved.LocalPath!);
            _server._onUserAuthenticated(_authenticatedUser!);
            LastActivityUtc = DateTimeOffset.UtcNow;
            var dirDisp = ToDisplayPath(resolved.VirtualPath);
            _server._accessTracker.RecordImmediateAccess(SessionKey, dirDisp, "Write");
            _server._logger.LogInformation("[FILE] [{Proto}] Created folder {DisplayPath} by {User}", _isEncryptedControl ? "FTPS" : "FTP", dirDisp, _authenticatedUser);
            await SendAsync($"257 \"{resolved.VirtualPath}\" created.");
        }

        private async Task HandleRemoveDirAsync(string arg)
        {
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), _server._configProvider(), _authenticatedUser!);
            if (!resolved.IsValid || resolved.IsVirtualRoot || !resolved.CanWrite)
            {
                await SendAsync("550 Permission denied.");
                return;
            }

            if (IsProtectedTrashTarget(resolved))
            {
                await SendAsync("550 Access denied: _Trash directories can only be deleted on the host PC.");
                return;
            }

            // Cannot delete share root directory itself
            if (string.Equals(resolved.LocalPath!.TrimEnd(Path.DirectorySeparatorChar),
                resolved.Share!.LocalPath.TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
            {
                await SendAsync("550 Cannot remove share root.");
                return;
            }

            if (!Directory.Exists(resolved.LocalPath))
            {
                await SendAsync("550 Directory not found.");
                return;
            }

            try
            {
                Directory.Delete(resolved.LocalPath!, recursive: false);
                _server._onUserAuthenticated(_authenticatedUser!);
                await SendAsync("250 Directory removed.");
            }
            catch (IOException)
            {
                await SendAsync("550 Directory is not empty or in use.");
            }
        }

        private async Task HandleRenameFromAsync(string arg)
        {
            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), _server._configProvider(), _authenticatedUser!);
            if (!resolved.IsValid || resolved.IsVirtualRoot || !resolved.CanWrite || IsProtectedTrashTarget(resolved) ||
                (!File.Exists(resolved.LocalPath) && !Directory.Exists(resolved.LocalPath)))
            {
                _renameFromLocalPath = string.Empty;
                await SendAsync("550 Source not found or access denied.");
                return;
            }

            _renameFromLocalPath = resolved.LocalPath!;
            _renameFromVirtualPath = resolved.VirtualPath;
            await SendAsync("350 Ready for destination name.");
        }

        private async Task HandleRenameToAsync(string arg)
        {
            if (string.IsNullOrEmpty(_renameFromLocalPath))
            {
                await SendAsync("503 Send RNFR first.");
                return;
            }

            var resolved = ResolveVirtualPath(CombineVirtualPath(_cwd, arg), _server._configProvider(), _authenticatedUser!);
            var src = _renameFromLocalPath;
            var srcVirt = _renameFromVirtualPath;
            _renameFromLocalPath = string.Empty;
            _renameFromVirtualPath = string.Empty;

            if (!resolved.IsValid || resolved.IsVirtualRoot || !resolved.CanWrite)
            {
                await SendAsync("550 Destination access denied.");
                return;
            }

            if (File.Exists(src))
            {
                File.Move(src, resolved.LocalPath!, overwrite: true);
            }
            else if (Directory.Exists(src))
            {
                Directory.Move(src, resolved.LocalPath!);
            }
            else
            {
                await SendAsync("550 Source no longer exists.");
                return;
            }

            _server._onUserAuthenticated(_authenticatedUser!);
            LastActivityUtc = DateTimeOffset.UtcNow;
            var toDisp = ToDisplayPath(resolved.VirtualPath);
            _server._accessTracker.RecordImmediateAccess(SessionKey, toDisp, "Write");
            _server._logger.LogInformation("[FILE] [{Proto}] Renamed {From} -> {To} by {User}", _isEncryptedControl ? "FTPS" : "FTP", ToDisplayPath(srcVirt), toDisp, _authenticatedUser);
            await SendAsync("250 Rename successful.");
        }

        private void DisposeDataEndpoints()
        {
            try { _passiveListener?.Stop(); } catch { }
            _passiveListener = null;
            if (_passivePort > 0)
            {
                _server.ReleasePassivePort(_passivePort);
                _passivePort = 0;
            }
            _activeEndpoint = null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            DisposeDataEndpoints();
            try { _reader.Dispose(); } catch { }
            try { _writer.Dispose(); } catch { }
            try { _controlSslStream?.Dispose(); } catch { }
            try { _controlStream.Dispose(); } catch { }
            try { _controlClient.Dispose(); } catch { }
        }
    }
}

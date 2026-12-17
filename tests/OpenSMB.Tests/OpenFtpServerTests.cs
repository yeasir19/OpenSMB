using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenSMB.Core.Models;
using OpenSMB.Service.Engine;
using OpenSMB.Service.Ftp;
using Xunit;

namespace OpenSMB.Tests;

public sealed class OpenFtpServerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _rwShareDir;
    private readonly string _roShareDir;

    public OpenFtpServerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "OpenSMB_FtpTest_" + Guid.NewGuid().ToString("N"));
        _rwShareDir = Path.Combine(_tempDir, "CamUploads");
        _roShareDir = Path.Combine(_tempDir, "ReadOnlyDocs");
        Directory.CreateDirectory(_rwShareDir);
        Directory.CreateDirectory(_roShareDir);
        File.WriteAllText(Path.Combine(_roShareDir, "readme.txt"), "hello-from-ro");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task OpenFtpServer_EnforcesAuthPermissionsTraversal_AndTransfersFilesViaPasv()
    {
        var cfg = new AppConfig
        {
            Server = new ServerSettings
            {
                EnableFtpServer = true,
                FtpPort = 0,
                FtpPassivePortStart = 51100,
                FtpPassivePortEnd = 51130,
                EnableAutoBan = true,
                AutoBanMaxAttempts = 3,
                AutoBanDurationMinutes = 5
            },
            Users =
            {
                new UserConfig { Username = "camuser", Password = "CamPass!1", IsEnabled = true },
                new UserConfig { Username = "disabled_u", Password = "Disabled!1", IsEnabled = false },
                new UserConfig { Username = "winuser", UseWindowsAuth = true, IsEnabled = true }
            },
            Groups =
            {
                new GroupConfig { Name = "Cameras", Members = { "camuser" } }
            },
            Shares =
            {
                new ShareConfig
                {
                    Name = "CamUploads",
                    LocalPath = _rwShareDir,
                    AllowAllAuthenticatedRead = false,
                    ReadWriteGroups = { "Cameras" }
                },
                new ShareConfig
                {
                    Name = "ReadOnlyDocs",
                    LocalPath = _roShareDir,
                    AllowAllAuthenticatedRead = true,
                    AllowAllAuthenticatedWrite = false
                }
            }
        };

        var stats = new TransferStats();
        var brute = new BruteForceTracker();
        var authLogins = new List<string>();
        using var ftp = new OpenFtpServer(
            () => cfg,
            stats,
            brute,
            u => authLogins.Add(u),
            NullLogger.Instance,
            windowsAuthValidator: (u, p) => u == "winuser" && p == "WinPass!9");

        var (started, msg) = ftp.Start(IPAddress.Loopback, 0, 51100, 51130);
        Assert.True(started, msg);
        Assert.True(ftp.Port > 0);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ftp.Port);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

        Assert.StartsWith("220 ", await reader.ReadLineAsync());

        // Reject disabled account
        await writer.WriteLineAsync("USER disabled_u");
        Assert.StartsWith("331 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("PASS Disabled!1");
        Assert.StartsWith("530 ", await reader.ReadLineAsync());

        // Valid login for camuser
        await writer.WriteLineAsync("USER camuser");
        Assert.StartsWith("331 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("PASS CamPass!1");
        Assert.StartsWith("230 ", await reader.ReadLineAsync());
        Assert.Contains("camuser", authLogins);

        // Traversal attempt out of virtual root stays safely at "/"
        await writer.WriteLineAsync("CWD /../../../../Windows/System32");
        var cwdResp = await reader.ReadLineAsync();
        Assert.NotNull(cwdResp);
        // Should fail because "Windows" is not a share
        Assert.StartsWith("550 ", cwdResp);

        // LIST virtual root shows CamUploads and ReadOnlyDocs
        await writer.WriteLineAsync("PASV");
        var pasvRoot = await reader.ReadLineAsync();
        Assert.StartsWith("227 ", pasvRoot);
        int p1 = ParsePasvPort(pasvRoot!);
        using (var data = new TcpClient())
        {
            await data.ConnectAsync(IPAddress.Loopback, p1);
            await writer.WriteLineAsync("LIST");
            Assert.StartsWith("150 ", await reader.ReadLineAsync());
            using var dr = new StreamReader(data.GetStream(), Encoding.UTF8);
            var listing = await dr.ReadToEndAsync();
            Assert.Contains("CamUploads", listing);
            Assert.Contains("ReadOnlyDocs", listing);
            Assert.StartsWith("226 ", await reader.ReadLineAsync());
        }

        // Upload blocked on ReadOnlyDocs
        await writer.WriteLineAsync("CWD /ReadOnlyDocs");
        Assert.StartsWith("250 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("STOR hack.txt");
        Assert.StartsWith("550 ", await reader.ReadLineAsync());

        // Download works on ReadOnlyDocs
        await writer.WriteLineAsync("PASV");
        int p2 = ParsePasvPort((await reader.ReadLineAsync())!);
        using (var data = new TcpClient())
        {
            await data.ConnectAsync(IPAddress.Loopback, p2);
            await writer.WriteLineAsync("RETR readme.txt");
            Assert.StartsWith("150 ", await reader.ReadLineAsync());
            using var dr = new StreamReader(data.GetStream(), Encoding.UTF8);
            Assert.Equal("hello-from-ro", await dr.ReadToEndAsync());
            Assert.StartsWith("226 ", await reader.ReadLineAsync());
        }

        // Upload & Download work on CamUploads (group ReadWrite grant)
        await writer.WriteLineAsync("CWD /CamUploads");
        Assert.StartsWith("250 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("MKD sub1");
        Assert.StartsWith("257 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("PASV");
        int p3 = ParsePasvPort((await reader.ReadLineAsync())!);
        using (var data = new TcpClient())
        {
            await data.ConnectAsync(IPAddress.Loopback, p3);
            await writer.WriteLineAsync("STOR sub1/snap.jpg");
            Assert.StartsWith("150 ", await reader.ReadLineAsync());
            var payload = Encoding.ASCII.GetBytes("JPEG_PAYLOAD_12345");
            await data.GetStream().WriteAsync(payload);
            data.Close();
            Assert.StartsWith("226 ", await reader.ReadLineAsync());
        }
        Assert.Equal("JPEG_PAYLOAD_12345", File.ReadAllText(Path.Combine(_rwShareDir, "sub1", "snap.jpg")));
        Assert.True(stats.TotalBytesRead > 0);
        Assert.True(stats.TotalBytesWritten > 0);

        await writer.WriteLineAsync("QUIT");
        Assert.StartsWith("221 ", await reader.ReadLineAsync());
    }

    [Fact]
    public async Task OpenFtpServer_RejectsAnonymousProbe_ThenAllowsValidUser()
    {
        var cfg = new AppConfig
        {
            Server = new ServerSettings
            {
                EnableFtpServer = true,
                FtpPort = 0,
                FtpPassivePortStart = 51140,
                FtpPassivePortEnd = 51150,
                EnableAutoBan = false
            },
            Users = { new UserConfig { Username = "alice", Password = "Secret!1", IsEnabled = true } },
            Shares = { new ShareConfig { Name = "Docs", LocalPath = _roShareDir, AllowAllAuthenticatedRead = true } }
        };

        using var ftp = new OpenFtpServer(() => cfg, new TransferStats(), new BruteForceTracker(), _ => { }, NullLogger.Instance);
        var (started, msg) = ftp.Start(IPAddress.Loopback, 0, 51140, 51150);
        Assert.True(started, msg);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ftp.Port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        using var writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };

        Assert.StartsWith("220 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("USER anonymous");
        Assert.StartsWith("331 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("PASS chrome@example.com");
        Assert.StartsWith("530 ", await reader.ReadLineAsync());

        await writer.WriteLineAsync("USER alice");
        Assert.StartsWith("331 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("PASS Secret!1");
        Assert.StartsWith("230 ", await reader.ReadLineAsync());

        await writer.WriteLineAsync("QUIT");
        Assert.StartsWith("221 ", await reader.ReadLineAsync());
    }

    [Fact]
    public async Task OpenFtpServer_SupportsExplicitFtps_AndEnforcesRequireFtpsWhenEnabled()
    {
        var cfg = new AppConfig
        {
            Server = new ServerSettings
            {
                EnableFtpServer = true,
                FtpPort = 0,
                FtpPassivePortStart = 51160,
                FtpPassivePortEnd = 51170,
                RequireFtps = true,
                EnableAutoBan = false
            },
            Users = { new UserConfig { Username = "tlsuser", Password = "TlsPass!1", IsEnabled = true } },
            Shares = { new ShareConfig { Name = "Docs", LocalPath = _roShareDir, AllowAllAuthenticatedRead = true } }
        };

        using var ftp = new OpenFtpServer(() => cfg, new TransferStats(), new BruteForceTracker(), _ => { }, NullLogger.Instance);
        var (started, msg) = ftp.Start(IPAddress.Loopback, 0, 51160, 51170);
        Assert.True(started, msg);
        Assert.True(ftp.IsTlsAvailable);
        Assert.False(string.IsNullOrWhiteSpace(ftp.CertificateThumbprint));

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ftp.Port);
        using var stream = client.GetStream();
        using var plainReader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        using var plainWriter = new StreamWriter(stream, Encoding.UTF8, leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" };

        Assert.StartsWith("220 ", await plainReader.ReadLineAsync());

        // Plaintext USER must be rejected with 534 when RequireFtps is enabled
        await plainWriter.WriteLineAsync("USER tlsuser");
        Assert.StartsWith("534 ", await plainReader.ReadLineAsync());

        // Upgrade control connection via AUTH TLS
        await plainWriter.WriteLineAsync("AUTH TLS");
        Assert.StartsWith("234 ", await plainReader.ReadLineAsync());

        await using var sslControl = new SslStream(stream, leaveInnerStreamOpen: true, (_, _, _, _) => true);
        await sslControl.AuthenticateAsClientAsync("localhost");
        Assert.True(sslControl.IsEncrypted);

        using var tlsReader = new StreamReader(sslControl, Encoding.UTF8, leaveOpen: true);
        using var tlsWriter = new StreamWriter(sslControl, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" };

        await tlsWriter.WriteLineAsync("PBSZ 0");
        Assert.StartsWith("200 ", await tlsReader.ReadLineAsync());
        await tlsWriter.WriteLineAsync("PROT P");
        Assert.StartsWith("200 ", await tlsReader.ReadLineAsync());

        await tlsWriter.WriteLineAsync("USER tlsuser");
        Assert.StartsWith("331 ", await tlsReader.ReadLineAsync());
        await tlsWriter.WriteLineAsync("PASS TlsPass!1");
        Assert.StartsWith("230 ", await tlsReader.ReadLineAsync());

        await tlsWriter.WriteLineAsync("PASV");
        int pasvPort = ParsePasvPort((await tlsReader.ReadLineAsync())!);
        using (var dataTcp = new TcpClient())
        {
            await dataTcp.ConnectAsync(IPAddress.Loopback, pasvPort);
            await tlsWriter.WriteLineAsync("LIST");
            Assert.StartsWith("150 ", await tlsReader.ReadLineAsync());

            await using var sslData = new SslStream(dataTcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
            await sslData.AuthenticateAsClientAsync("localhost");
            using var dataReader = new StreamReader(sslData, Encoding.UTF8);
            var listing = await dataReader.ReadToEndAsync();
            Assert.Contains("Docs", listing);
            Assert.StartsWith("226 ", await tlsReader.ReadLineAsync());
        }

        await tlsWriter.WriteLineAsync("QUIT");
        Assert.StartsWith("221 ", await tlsReader.ReadLineAsync());
    }

    private static int ParsePasvPort(string line)
    {
        var match = Regex.Match(line, @"\((\d+),(\d+),(\d+),(\d+),(\d+),(\d+)\)");
        Assert.True(match.Success, $"Invalid PASV response: {line}");
        int hi = int.Parse(match.Groups[5].Value);
        int lo = int.Parse(match.Groups[6].Value);
        return (hi << 8) | lo;
    }

    [Fact]
    public async Task OpenFtpServer_EnforcesPerShareQuota_AndSoftDeletesToTrashOnDele()
    {
        var storage = new ShareStorageService(NullLogger.Instance);
        var share = new ShareConfig
        {
            Name = "CamUploads",
            LocalPath = _rwShareDir,
            AllowAllAuthenticatedRead = true,
            AllowAllAuthenticatedWrite = true,
            QuotaGb = 1,
            EnableRecycleBin = true,
            RecycleBinRetentionDays = 30
        };
        var cfg = new AppConfig
        {
            Server = new ServerSettings
            {
                EnableFtpServer = true,
                FtpPort = 0,
                FtpPassivePortStart = 51180,
                FtpPassivePortEnd = 51190,
                RequireFtps = false,
                EnableAutoBan = false
            },
            Users = { new UserConfig { Username = "ftpuser", Password = "FtpPass!1", IsEnabled = true } },
            Shares = { share }
        };

        using var ftp = new OpenFtpServer(
            () => cfg,
            new TransferStats(),
            new BruteForceTracker(),
            _ => { },
            NullLogger.Instance,
            storageService: storage);
        var (started, msg) = ftp.Start(IPAddress.Loopback, 0, 51180, 51190);
        Assert.True(started, msg);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ftp.Port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };

        Assert.StartsWith("220 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("USER ftpuser");
        Assert.StartsWith("331 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("PASS FtpPass!1");
        Assert.StartsWith("230 ", await reader.ReadLineAsync());

        // 1. Seed a file so we can test DELE soft-delete into _Trash
        File.WriteAllText(Path.Combine(_rwShareDir, "clip.txt"), "camera-frame-001");
        await writer.WriteLineAsync("CWD /CamUploads");
        Assert.StartsWith("250 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("DELE clip.txt");
        Assert.StartsWith("250 ", await reader.ReadLineAsync());

        Assert.False(File.Exists(Path.Combine(_rwShareDir, "clip.txt")));
        var trashed = Directory.GetFiles(Path.Combine(_rwShareDir, "_Trash"), "clip.txt", SearchOption.AllDirectories);
        Assert.Single(trashed);

        // Deleting or entering _Trash directly via FTP must be denied & hidden from LIST (host PC only)
        var trashVirtRel = Path.GetRelativePath(_rwShareDir, trashed[0]).Replace('\\', '/');
        await writer.WriteLineAsync($"DELE /CamUploads/{trashVirtRel}");
        Assert.StartsWith("550 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("CWD /CamUploads/_Trash");
        Assert.StartsWith("550 ", await reader.ReadLineAsync());
        await writer.WriteLineAsync("PASV");
        int listPasv = ParsePasvPort((await reader.ReadLineAsync())!);
        using (var listTcp = new TcpClient())
        {
            await listTcp.ConnectAsync(IPAddress.Loopback, listPasv);
            await writer.WriteLineAsync("NLST /CamUploads");
            Assert.StartsWith("150 ", await reader.ReadLineAsync());
            using var lr = new StreamReader(listTcp.GetStream(), Encoding.UTF8);
            var nlst = await lr.ReadToEndAsync();
            Assert.DoesNotContain("_Trash", nlst, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("226 ", await reader.ReadLineAsync());
        }
        Assert.True(File.Exists(trashed[0]));

        // IPv4-mapped IPv6 endpoints are normalized cleanly without ::ffff: wrapper
        var mapped = OpenFtpServer.NormalizeEndPoint(new IPEndPoint(IPAddress.Parse("::ffff:192.168.7.6"), 46994));
        Assert.NotNull(mapped);
        Assert.Equal("192.168.7.6:46994", mapped!.ToString());

        // 2. When used bytes reach 1 GB quota, STOR is rejected with 552
        storage.AddBytesDelta("CamUploads", 1024L * 1024L * 1024L);
        await writer.WriteLineAsync("STOR blocked.txt");
        var quotaResp = await reader.ReadLineAsync();
        Assert.NotNull(quotaResp);
        Assert.StartsWith("552 ", quotaResp);
        Assert.False(File.Exists(Path.Combine(_rwShareDir, "blocked.txt")));

        await writer.WriteLineAsync("QUIT");
        Assert.StartsWith("221 ", await reader.ReadLineAsync());
    }

    [Fact]
    public async Task OpenFtpServer_AllowsCameraDirectRootMkdAndStor_WithSingleWritableShareAndDefaultShare()
    {
        var secondRwDir = Path.Combine(_tempDir, "SecondWritable");
        Directory.CreateDirectory(secondRwDir);

        var cfg = new AppConfig
        {
            Server = new ServerSettings
            {
                EnableFtpServer = true,
                FtpPort = 0,
                FtpPassivePortStart = 51191,
                FtpPassivePortEnd = 51199,
                EnableAutoBan = false,
                FtpDefaultShare = ""
            },
            Users = { new UserConfig { Username = "admin", Password = "CamPass!1", IsEnabled = true } },
            Shares =
            {
                // 1 writable share + 2 read-only shares (matches Hikvision camera setup)
                new ShareConfig { Name = "CamUploads", LocalPath = _rwShareDir, AllowAllAuthenticatedRead = true, AllowAllAuthenticatedWrite = true },
                new ShareConfig { Name = "ReadOnly1", LocalPath = _roShareDir, AllowAllAuthenticatedRead = true, AllowAllAuthenticatedWrite = false },
                new ShareConfig { Name = "ReadOnly2", LocalPath = _roShareDir, AllowAllAuthenticatedRead = true, AllowAllAuthenticatedWrite = false }
            }
        };

        using var ftp = new OpenFtpServer(() => cfg, new TransferStats(), new BruteForceTracker(), _ => { }, NullLogger.Instance);
        var (started, msg) = ftp.Start(IPAddress.Loopback, 0, 51191, 51199);
        Assert.True(started, msg);

        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, ftp.Port);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };

            Assert.StartsWith("220 ", await reader.ReadLineAsync());
            await writer.WriteLineAsync("USER admin");
            Assert.StartsWith("331 ", await reader.ReadLineAsync());
            await writer.WriteLineAsync("PASS CamPass!1");
            Assert.StartsWith("230 ", await reader.ReadLineAsync());

            // Camera stays at "/" and tests MKD + CWD + STOR + DELE + RMD directly in "/"
            await writer.WriteLineAsync("MKD hik_test_dir");
            Assert.StartsWith("257 ", await reader.ReadLineAsync());
            Assert.True(Directory.Exists(Path.Combine(_rwShareDir, "hik_test_dir")));

            await writer.WriteLineAsync("CWD hik_test_dir");
            Assert.StartsWith("250 ", await reader.ReadLineAsync());

            await writer.WriteLineAsync("PASV");
            int pasvPort = ParsePasvPort((await reader.ReadLineAsync())!);
            using (var dataTcp = new TcpClient())
            {
                await dataTcp.ConnectAsync(IPAddress.Loopback, pasvPort);
                await writer.WriteLineAsync("STOR cam_probe.jpg");
                Assert.StartsWith("150 ", await reader.ReadLineAsync());
                await dataTcp.GetStream().WriteAsync("JPEG_TEST"u8.ToArray());
            }
            Assert.StartsWith("226 ", await reader.ReadLineAsync());
            Assert.Equal("JPEG_TEST", File.ReadAllText(Path.Combine(_rwShareDir, "hik_test_dir", "cam_probe.jpg")));

            await writer.WriteLineAsync("DELE cam_probe.jpg");
            Assert.StartsWith("250 ", await reader.ReadLineAsync());
            await writer.WriteLineAsync("CDUP");
            Assert.StartsWith("250 ", await reader.ReadLineAsync());
            await writer.WriteLineAsync("RMD hik_test_dir");
            Assert.StartsWith("250 ", await reader.ReadLineAsync());
            Assert.False(Directory.Exists(Path.Combine(_rwShareDir, "hik_test_dir")));

            // Adding a 2nd writable share with Auto ("") blocks ambiguous root MKD;
            // setting FtpDefaultShare = "SecondWritable" routes root MKD there cleanly.
            await writer.WriteLineAsync("CWD /");
            Assert.StartsWith("250 ", await reader.ReadLineAsync());

            cfg.Shares.Add(new ShareConfig
            {
                Name = "SecondWritable",
                LocalPath = secondRwDir,
                AllowAllAuthenticatedRead = true,
                AllowAllAuthenticatedWrite = true
            });

            await writer.WriteLineAsync("MKD ambiguous_dir");
            Assert.StartsWith("550 ", await reader.ReadLineAsync());

            cfg.Server.FtpDefaultShare = "SecondWritable";
            await writer.WriteLineAsync("MKD routed_dir");
            Assert.StartsWith("257 ", await reader.ReadLineAsync());
            Assert.True(Directory.Exists(Path.Combine(secondRwDir, "routed_dir")));

            // Open a 2nd parallel FTP worker socket from the same IP & user -> must merge into 1 session
            using var secondClient = new TcpClient();
            await secondClient.ConnectAsync(IPAddress.Loopback, ftp.Port);
            using var secondStream = secondClient.GetStream();
            using var r2 = new StreamReader(secondStream, Encoding.UTF8);
            using var w2 = new StreamWriter(secondStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
            Assert.StartsWith("220 ", await r2.ReadLineAsync());
            await w2.WriteLineAsync("USER admin");
            Assert.StartsWith("331 ", await r2.ReadLineAsync());
            await w2.WriteLineAsync("PASS CamPass!1");
            Assert.StartsWith("230 ", await r2.ReadLineAsync());

            // Verify both FTP page snapshots and unified ActiveSessionDto merge to 1 session & track activity
            Assert.Single(ftp.GetSessionSnapshots());
            var unified = ftp.GetActiveSessionDtos();
            Assert.Single(unified);
            Assert.Equal("admin", unified[0].Username);
            Assert.Equal("FTP", unified[0].Dialect);
            Assert.Contains(unified[0].RecentFiles, r => r.Path.Contains("routed_dir", StringComparison.OrdinalIgnoreCase));

            // Admin disconnect closes ALL worker sockets for that client IP
            Assert.True(ftp.DisconnectSessionByEndPoint(unified[0].ClientEndPoint));
            await Task.Delay(50);
            Assert.Empty(ftp.GetSessionSnapshots());
        }
    }
}

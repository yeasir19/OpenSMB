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
}

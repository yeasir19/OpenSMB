using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenSMB.Core.Models;
using OpenSMB.Core.Security;
using OpenSMB.Service.Engine;
using OpenSMB.Service.Logging;
using SMBLibrary;
using SMBLibrary.Win32;
using Xunit;
using FileAttributes = SMBLibrary.FileAttributes;

namespace OpenSMB.Tests;

public sealed class ServiceEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "OpenSMB_SvcTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void EvaluateAccess_EnforcesPerUserAndAllUserModes()
    {
        var customShare = new ShareConfig
        {
            Name = "Projects",
            AllowAllAuthenticatedRead = false,
            AllowAllAuthenticatedWrite = false,
            ReadOnlyUsers = { "viewer" },
            ReadWriteUsers = { "editor" }
        };

        Assert.False(OpenSmbServerEngine.EvaluateAccess(customShare, "", FileAccess.Read));
        Assert.False(OpenSmbServerEngine.EvaluateAccess(customShare, "stranger", FileAccess.Read));
        Assert.True(OpenSmbServerEngine.EvaluateAccess(customShare, "viewer", FileAccess.Read));
        Assert.False(OpenSmbServerEngine.EvaluateAccess(customShare, "viewer", FileAccess.Write));
        Assert.True(OpenSmbServerEngine.EvaluateAccess(customShare, "editor", FileAccess.Read));
        Assert.True(OpenSmbServerEngine.EvaluateAccess(customShare, "editor", FileAccess.Write));

        var allReadShare = new ShareConfig
        {
            Name = "Docs",
            AllowAllAuthenticatedRead = true,
            AllowAllAuthenticatedWrite = false,
            ReadWriteUsers = { "boss" }
        };

        Assert.True(OpenSmbServerEngine.EvaluateAccess(allReadShare, "anyone", FileAccess.Read));
        Assert.False(OpenSmbServerEngine.EvaluateAccess(allReadShare, "anyone", FileAccess.Write));
        Assert.True(OpenSmbServerEngine.EvaluateAccess(allReadShare, "boss", FileAccess.Write));
    }

    [Fact]
    public void Engine_RefusesStartWithoutUsers()
    {
        var store = new ConfigStore(Path.Combine(_tempDir, "config.json"));
        var portMgr = new Port445Manager();
        using var engine = new OpenSmbServerEngine(store, portMgr, NullLogger<OpenSmbServerEngine>.Instance);

        var (ok, message) = engine.Start();

        Assert.False(ok);
        Assert.Contains("Initial setup required", message);
        Assert.True(engine.GetStatus().NeedsInitialSetup);
    }

    [Fact]
    public void ObservableFileStore_TracksReadAndWriteBytes()
    {
        Directory.CreateDirectory(_tempDir);
        var inner = new NTDirectoryFileSystem(_tempDir);
        var stats = new TransferStats();
        var store = new ObservableFileStore("TestShare", inner, stats, NullLogger.Instance);

        var sec = new SecurityContext("alice", "WORKGROUP", null, null, null);
        var createStatus = store.CreateFile(
            out var handle,
            out _,
            "sample.txt",
            AccessMask.GENERIC_READ | AccessMask.GENERIC_WRITE | AccessMask.DELETE,
            FileAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write,
            CreateDisposition.FILE_OVERWRITE_IF,
            CreateOptions.FILE_NON_DIRECTORY_FILE,
            sec);

        Assert.Equal(NTStatus.STATUS_SUCCESS, createStatus);

        var payload = "Hello OpenSMB Audit!"u8.ToArray();
        var writeStatus = store.WriteFile(out var written, handle, 0, payload);
        Assert.Equal(NTStatus.STATUS_SUCCESS, writeStatus);
        Assert.Equal(payload.Length, written);

        var readStatus = store.ReadFile(out var readBytes, handle, 0, payload.Length);
        Assert.Equal(NTStatus.STATUS_SUCCESS, readStatus);
        Assert.Equal(payload, readBytes);

        Assert.Equal(payload.Length, stats.TotalBytesWritten);
        Assert.Equal(payload.Length, stats.TotalBytesRead);

        Assert.Equal(NTStatus.STATUS_SUCCESS, store.CloseFile(handle));
    }

    [Fact]
    public void Port445State_ReportsNotOwnedByOpenSmbOnUnusedHighPort()
    {
        var mgr = new Port445Manager();
        var state = mgr.InspectPort445(64445);

        Assert.False(state.IsPortBusy);
        Assert.False(state.IsOwnedByOpenSmb);
    }

    [Fact]
    public void TransferStats_UpdatesBandwidthLimitsWithoutThrowing()
    {
        var stats = new TransferStats();
        stats.UpdateLimits(10, 5);
        stats.AddRead(1024);
        stats.AddWritten(2048);

        Assert.Equal(1024, stats.TotalBytesRead);
        Assert.Equal(2048, stats.TotalBytesWritten);

        stats.UpdateLimits(0, 0);
        stats.AddRead(4096);
        Assert.Equal(5120, stats.TotalBytesRead);
    }

    [Fact]
    public void RollingFileLoggerProvider_ReloadsPersistedLogsAcrossRestarts()
    {
        var store = new ConfigStore(Path.Combine(_tempDir, "config.json"));
        var firstBuffer = new InMemoryLogBuffer();

        using (var provider1 = new RollingFileLoggerProvider(store, firstBuffer))
        {
            var logger = provider1.CreateLogger("RestartTest");
            logger.LogInformation("Persistent entry before service restart");
        }

        // Simulate service restart / update with a fresh buffer
        var restartedBuffer = new InMemoryLogBuffer();
        using var provider2 = new RollingFileLoggerProvider(store, restartedBuffer);
        var restoredLines = restartedBuffer.GetRecentLines();

        Assert.Contains(restoredLines, l => l.Contains("Persistent entry before service restart", StringComparison.Ordinal));
    }

    [Fact]
    public void BruteForceTracker_BansExpiresExemptsLoopbackAndUnbans()
    {
        var tracker = new BruteForceTracker();
        var t0 = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
        var attacker = System.Net.IPAddress.Parse("192.168.1.44");
        var mappedAttacker = System.Net.IPAddress.Parse("::ffff:192.168.1.44");

        // Loopback is always exempt
        for (int i = 0; i < 10; i++)
        {
            var (loopBanned, _, _) = tracker.RecordFailure(System.Net.IPAddress.Loopback, 3, 5, 15, t0);
            Assert.False(loopBanned);
        }
        Assert.False(tracker.IsBanned(System.Net.IPAddress.IPv6Loopback, out _, t0));

        // 3 failures within window trigger ban on 3rd attempt
        Assert.False(tracker.RecordFailure(attacker, 3, 5, 15, t0).NewlyBanned);
        Assert.False(tracker.RecordFailure(mappedAttacker, 3, 5, 15, t0.AddSeconds(10)).NewlyBanned);
        var third = tracker.RecordFailure(attacker, 3, 5, 15, t0.AddSeconds(20));
        Assert.True(third.NewlyBanned);
        Assert.Equal(3, third.Attempts);

        Assert.True(tracker.IsBanned(mappedAttacker, out var banRecord, t0.AddMinutes(5)));
        Assert.Equal("192.168.1.44", banRecord!.IpAddress);
        Assert.Single(tracker.GetActiveBans(t0.AddMinutes(5)));

        // Already banned should not fire NewlyBanned again
        Assert.False(tracker.RecordFailure(attacker, 3, 5, 15, t0.AddMinutes(6)).NewlyBanned);

        // Expires after 15 minutes
        Assert.False(tracker.IsBanned(attacker, out _, t0.AddSeconds(20).AddMinutes(16)));
        Assert.Empty(tracker.GetActiveBans(t0.AddSeconds(20).AddMinutes(16)));

        // Re-ban then test Unban + RecordSuccess + UnbanAll
        var secondIp = System.Net.IPAddress.Parse("10.0.0.9");
        tracker.RecordFailure(secondIp, 2, 5, 10, t0);
        tracker.RecordSuccess(secondIp); // resets count
        Assert.False(tracker.RecordFailure(secondIp, 2, 5, 10, t0.AddSeconds(5)).NewlyBanned);
        Assert.True(tracker.RecordFailure(secondIp, 2, 5, 10, t0.AddSeconds(6)).NewlyBanned);
        Assert.True(tracker.Unban("10.0.0.9"));
        Assert.False(tracker.IsBanned(secondIp, out _, t0.AddSeconds(7)));

        tracker.RecordFailure(attacker, 2, 5, 10, t0);
        tracker.RecordFailure(attacker, 2, 5, 10, t0.AddSeconds(1));
        Assert.Equal(1, tracker.UnbanAll());
        Assert.Empty(tracker.GetActiveBans(t0.AddSeconds(2)));
    }

    [Fact]
    public void ObservableFileStore_EnforcesLowDiskWriteProtectionWhileAllowingReads()
    {
        Directory.CreateDirectory(_tempDir);
        long minFreeBytes = 0;
        var inner = new NTDirectoryFileSystem(_tempDir);
        var stats = new TransferStats();
        var store = new ObservableFileStore("ProtectShare", _tempDir, inner, stats, () => minFreeBytes, NullLogger.Instance);
        var sec = new SecurityContext("alice", "WORKGROUP", null, null, null);

        // First create a readable file while threshold is disabled
        Assert.Equal(NTStatus.STATUS_SUCCESS, store.CreateFile(
            out var seedHandle,
            out _,
            "existing.txt",
            AccessMask.GENERIC_READ | AccessMask.GENERIC_WRITE,
            FileAttributes.Normal,
            ShareAccess.Read | ShareAccess.Write,
            CreateDisposition.FILE_OVERWRITE_IF,
            CreateOptions.FILE_NON_DIRECTORY_FILE,
            sec));

        var initialBytes = "Existing data"u8.ToArray();
        Assert.Equal(NTStatus.STATUS_SUCCESS, store.WriteFile(out _, seedHandle, 0, initialBytes));

        // Enable an impossibly high threshold (100 TB) so any real disk is below minimum free space
        minFreeBytes = 100L * 1024 * 1024 * 1024 * 1024;

        // Open handle WriteFile must be blocked with STATUS_DISK_FULL
        Assert.Equal(NTStatus.STATUS_DISK_FULL, store.WriteFile(out var blockedWritten, seedHandle, initialBytes.Length, "more"u8.ToArray()));
        Assert.Equal(0, blockedWritten);
        Assert.Equal(NTStatus.STATUS_SUCCESS, store.CloseFile(seedHandle));

        // New write-intent CreateFile must fail with STATUS_DISK_FULL
        var newWriteCreate = store.CreateFile(
            out _,
            out _,
            "blocked.txt",
            AccessMask.GENERIC_WRITE,
            FileAttributes.Normal,
            ShareAccess.Read,
            CreateDisposition.FILE_CREATE,
            CreateOptions.FILE_NON_DIRECTORY_FILE,
            sec);
        Assert.Equal(NTStatus.STATUS_DISK_FULL, newWriteCreate);

        // Existing read-only open + ReadFile must continue working
        Assert.Equal(NTStatus.STATUS_SUCCESS, store.CreateFile(
            out var readHandle,
            out _,
            "existing.txt",
            AccessMask.GENERIC_READ,
            FileAttributes.Normal,
            ShareAccess.Read,
            CreateDisposition.FILE_OPEN,
            CreateOptions.FILE_NON_DIRECTORY_FILE,
            sec));
        Assert.Equal(NTStatus.STATUS_SUCCESS, store.ReadFile(out var readBack, readHandle, 0, initialBytes.Length));
        Assert.Equal(initialBytes, readBack);
        Assert.Equal(NTStatus.STATUS_SUCCESS, store.CloseFile(readHandle));
    }
}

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
}

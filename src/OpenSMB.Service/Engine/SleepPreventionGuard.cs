using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace OpenSMB.Service.Engine;

/// <summary>
/// Keeps Windows awake while active SMB/FTP sessions or recent file transfers are running
/// when enabled in Server Settings. Uses one dedicated OS thread so Win32 ES_CONTINUOUS state
/// is always set and cleared on the same thread.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SleepPreventionGuard : IDisposable
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    private readonly ILogger _logger;
    private readonly BlockingCollection<bool> _requests = new(new ConcurrentQueue<bool>());
    private readonly Thread _worker;
    private readonly Func<uint, uint> _setExecutionState;
    private volatile bool _isPreventing;
    private int _disposed;

    public bool IsPreventingSleep => _isPreventing;

    public SleepPreventionGuard(ILogger logger, Func<uint, uint>? setExecutionStateOverride = null)
    {
        _logger = logger;
        _setExecutionState = setExecutionStateOverride ?? SetThreadExecutionState;
        _worker = new Thread(RunLoop)
        {
            IsBackground = true,
            Name = "OpenSMB-SleepGuard"
        };
        _worker.Start();
    }

    public void Update(bool shouldPreventSleep)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (_isPreventing == shouldPreventSleep && _requests.Count > 0) return;
        try
        {
            _requests.Add(shouldPreventSleep);
        }
        catch (InvalidOperationException)
        {
            // Ignore during shutdown
        }
    }

    private void RunLoop()
    {
        bool current = false;
        try
        {
            foreach (var desired in _requests.GetConsumingEnumerable())
            {
                if (desired == current) continue;
                ApplyState(desired);
                current = desired;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (current)
            {
                ApplyState(false);
            }
        }
    }

    private void ApplyState(bool prevent)
    {
        try
        {
            uint flags = prevent ? (EsContinuous | EsSystemRequired) : EsContinuous;
            uint prev = _setExecutionState(flags);
            if (prev != 0)
            {
                _isPreventing = prevent;
                _logger.LogInformation(prevent
                    ? "[POWER] Preventing Windows sleep while transfers/sessions are active."
                    : "[POWER] Released sleep prevention lock (idle/stopped).");
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[POWER] Failed updating thread execution state.");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _isPreventing = false;
        _requests.CompleteAdding();
        try { _worker.Join(TimeSpan.FromSeconds(1)); } catch { }
        _requests.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}

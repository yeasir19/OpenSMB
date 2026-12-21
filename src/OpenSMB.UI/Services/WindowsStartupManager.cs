using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace OpenSMB.UI.Services;

/// <summary>
/// Manages elevated Windows-logon startup for OpenSMB UI in System Tray.
/// Uses Task Scheduler (InteractiveToken + HighestAvailable) because Windows UAC blocks
/// requireAdministrator executables from auto-starting via HKCU\...\Run.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsStartupManager
{
    public const string ScheduledTaskName = "OpenSMB Tray Startup";
    public const string DefaultRegistryPrefsPath = @"Software\OpenSMB";
    public const string DefaultRegistryRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string LegacyRunValueName = "OpenSMB";
    public const string StartupConfiguredValueName = "StartupConfigured";
    public const string WindowsStartupEnabledValueName = "WindowsStartupEnabled";
    public const string StartupExePathValueName = "StartupExePath";

    private readonly string _prefsPath;
    private readonly string _runPath;
    private readonly Func<string, (int ExitCode, string StdOut, string StdErr)> _runSchtasks;
    private readonly Func<string?> _getProcessPath;
    private readonly Func<string> _getCurrentUserId;

    public static WindowsStartupManager Default { get; } = new();

    public WindowsStartupManager(
        string prefsPath = DefaultRegistryPrefsPath,
        string runPath = DefaultRegistryRunPath,
        Func<string, (int ExitCode, string StdOut, string StdErr)>? runSchtasks = null,
        Func<string?>? getProcessPath = null,
        Func<string>? getCurrentUserId = null)
    {
        _prefsPath = prefsPath;
        _runPath = runPath;
        _runSchtasks = runSchtasks ?? RunSchtasksProcess;
        _getProcessPath = getProcessPath ?? (() => Environment.ProcessPath);
        _getCurrentUserId = getCurrentUserId ?? (() =>
        {
            try { return WindowsIdentity.GetCurrent().Name; }
            catch { return $"{Environment.UserDomainName}\\{Environment.UserName}"; }
        });
    }

    public bool IsEnabled()
    {
        try
        {
            using var prefsKey = Registry.CurrentUser.OpenSubKey(_prefsPath);
            var explicitSetting = prefsKey?.GetValue(WindowsStartupEnabledValueName);
            if (explicitSetting is int intVal)
            {
                return intVal != 0;
            }

            if (prefsKey?.GetValue(StartupConfiguredValueName) is null)
            {
                return true;
            }

            using var runKey = Registry.CurrentUser.OpenSubKey(_runPath);
            return runKey?.GetValue(LegacyRunValueName) is not null;
        }
        catch
        {
            return true;
        }
    }

    public void EnsureConfigured()
    {
        try
        {
            bool shouldEnable = IsEnabled();
            bool hadLegacyRunEntry = HasLegacyRunValue();
            string? cachedExePath;
            using (var prefsKey = Registry.CurrentUser.CreateSubKey(_prefsPath))
            {
                cachedExePath = prefsKey.GetValue(StartupExePathValueName) as string;
            }

            string? currentExePath = NormalizeExePath(_getProcessPath());

            if (hadLegacyRunEntry)
            {
                RemoveLegacyRunEntry();
            }

            if (!shouldEnable)
            {
                using var prefsKey = Registry.CurrentUser.CreateSubKey(_prefsPath);
                prefsKey.SetValue(StartupConfiguredValueName, 1, RegistryValueKind.DWord);
                prefsKey.SetValue(WindowsStartupEnabledValueName, 0, RegistryValueKind.DWord);
                DeleteScheduledTaskIfExists();
                return;
            }

            bool needsTaskSync = hadLegacyRunEntry ||
                                 !string.Equals(cachedExePath, currentExePath, StringComparison.OrdinalIgnoreCase) ||
                                 !IsScheduledTaskUpToDate(currentExePath);

            if (needsTaskSync)
            {
                SetEnabled(true);
            }
            else
            {
                using var prefsKey = Registry.CurrentUser.CreateSubKey(_prefsPath);
                prefsKey.SetValue(StartupConfiguredValueName, 1, RegistryValueKind.DWord);
                prefsKey.SetValue(WindowsStartupEnabledValueName, 1, RegistryValueKind.DWord);
            }
        }
        catch
        {
            // Startup self-healing is best effort and must never block opening the UI
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            RemoveLegacyRunEntry();

            using var prefsKey = Registry.CurrentUser.CreateSubKey(_prefsPath);
            prefsKey.SetValue(StartupConfiguredValueName, 1, RegistryValueKind.DWord);
            prefsKey.SetValue(WindowsStartupEnabledValueName, enabled ? 1 : 0, RegistryValueKind.DWord);

            if (!enabled)
            {
                DeleteScheduledTaskIfExists();
                prefsKey.DeleteValue(StartupExePathValueName, throwOnMissingValue: false);
                return;
            }

            var exePath = NormalizeExePath(_getProcessPath());
            if (string.IsNullOrEmpty(exePath))
            {
                return;
            }

            var xml = BuildLogonTaskXml(exePath, "--minimized", _getCurrentUserId());
            var tempXml = Path.Combine(Path.GetTempPath(), $"opensmb-startup-{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(tempXml, xml, Encoding.Unicode);
                var result = _runSchtasks($"/Create /TN \"{ScheduledTaskName}\" /XML \"{tempXml}\" /F");
                if (result.ExitCode == 0)
                {
                    prefsKey.SetValue(StartupExePathValueName, exePath, RegistryValueKind.String);
                }
            }
            finally
            {
                try { File.Delete(tempXml); } catch { }
            }
        }
        catch
        {
            // Best effort
        }
    }

    public static string BuildLogonTaskXml(string exePath, string arguments, string userId)
    {
        var cleanExe = NormalizeExePath(exePath) ?? string.Empty;
        var escapedUser = SecurityElement.Escape(userId.Trim());
        var escapedExe = SecurityElement.Escape(cleanExe);
        var escapedArgs = SecurityElement.Escape(arguments.Trim());

        return $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>Starts OpenSMB Dashboard minimized in the System Tray when the user signs into Windows.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{escapedUser}</UserId>
      <Delay>PT3S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{escapedUser}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>false</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{escapedExe}</Command>
      <Arguments>{escapedArgs}</Arguments>
    </Exec>
  </Actions>
</Task>
""";
    }

    private bool HasLegacyRunValue()
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(_runPath);
            return runKey?.GetValue(LegacyRunValueName) is not null;
        }
        catch
        {
            return false;
        }
    }

    private void RemoveLegacyRunEntry()
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(_runPath, writable: true);
            runKey?.DeleteValue(LegacyRunValueName, throwOnMissingValue: false);
        }
        catch { }
    }

    private bool IsScheduledTaskUpToDate(string? expectedExePath)
    {
        if (string.IsNullOrEmpty(expectedExePath))
        {
            return false;
        }

        var query = _runSchtasks($"/Query /TN \"{ScheduledTaskName}\" /XML");
        if (query.ExitCode != 0 || string.IsNullOrWhiteSpace(query.StdOut))
        {
            return false;
        }

        return query.StdOut.Contains(expectedExePath, StringComparison.OrdinalIgnoreCase) &&
               query.StdOut.Contains("HighestAvailable", StringComparison.OrdinalIgnoreCase);
    }

    private void DeleteScheduledTaskIfExists()
    {
        var check = _runSchtasks($"/Query /TN \"{ScheduledTaskName}\"");
        if (check.ExitCode == 0)
        {
            _runSchtasks($"/Delete /TN \"{ScheduledTaskName}\" /F");
        }
    }

    private static string? NormalizeExePath(string? rawPath) =>
        string.IsNullOrWhiteSpace(rawPath) ? null : rawPath.Trim().Trim('"');

    private static (int ExitCode, string StdOut, string StdErr) RunSchtasksProcess(string arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(10000);
        return (process.ExitCode, stdout, stderr);
    }
}

using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using OpenSMB.Core.Models;

namespace OpenSMB.Service.Engine;

[SupportedOSPlatform("windows")]
public sealed class Port445Manager
{
    private const string LanmanServiceName = "LanmanServer";
    private const string Srv1DriverName = "srv";
    private const string Srv2DriverName = "srv2";
    private const string SrvNetDriverName = "srvnet";
    private const string FirewallRuleName = "OpenSMB Server (TCP-In 445)";
    private const string FtpFirewallRuleName = "OpenSMB FTP Server (TCP-In)";

    public Port445StateDto InspectPort445(int port = 445)
    {
        var state = new Port445StateDto
        {
            LanmanServerStatus = GetServiceStatus(LanmanServiceName)
        };

        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        state.IsPortBusy = listeners.Any(ep => ep.Port == port);

        if (state.IsPortBusy)
        {
            var pid = FindListeningPid(port);
            state.OwningPid = pid;
            if (pid.HasValue)
            {
                state.IsOwnedByOpenSmb = pid.Value == Environment.ProcessId;
                state.OwningProcessName = pid.Value == 4
                    ? "System (Windows Kernel / srvnet)"
                    : TryGetProcessName(pid.Value);

                if (pid.Value == 4 &&
                    IsStoppedOrMissing(state.LanmanServerStatus) &&
                    IsStoppedOrMissing(GetServiceStatus(SrvNetDriverName)))
                {
                    state.RequiresRebootToFreePort = true;
                }
            }
        }

        return state;
    }

    public (bool Success, string Message, Port445StateDto State) FreePort445(int port = 445)
    {
        try
        {
            // 1. Stop and disable LanmanServer + SMB kernel drivers (srv / srv2 / srvnet) so PID 4 releases Port 445 without reboot.
            DisableAndStopService(LanmanServiceName, TimeSpan.FromSeconds(15));
            DisableAndStopService(Srv1DriverName, TimeSpan.FromSeconds(8));
            DisableAndStopService(Srv2DriverName, TimeSpan.FromSeconds(8));
            DisableAndStopService(SrvNetDriverName, TimeSpan.FromSeconds(10));

            // 2. Ensure Firewall allows inbound TCP on the configured port.
            EnsureFirewallRule(port);

            // 3. Poll briefly for Windows TCP stack to tear down PID 4 kernel listener; if srvnet stayed up, force stop dependents.
            var state = WaitForPortRelease(port, maxWaitMs: 4000);
            if (state.IsPortBusy && state.OwningPid == 4)
            {
                if (!IsStoppedOrMissing(GetServiceStatus(SrvNetDriverName)))
                {
                    ForceStopServiceTree(SrvNetDriverName);
                    DisableAndStopService(Srv2DriverName, TimeSpan.FromSeconds(6));
                    DisableAndStopService(SrvNetDriverName, TimeSpan.FromSeconds(8));
                }

                state = WaitForPortRelease(port, maxWaitMs: 6000);
            }

            if (state.IsPortBusy && state.OwningPid == 4)
            {
                state.RequiresRebootToFreePort = IsStoppedOrMissing(GetServiceStatus(SrvNetDriverName));
                return (
                    false,
                    state.RequiresRebootToFreePort
                        ? "LanmanServer and srvnet stopped, but Windows kernel still holds Port 445. Reboot once to release it completely."
                        : "Windows kernel driver (srvnet) could not be stopped automatically while another dependent service holds it. Close conflicting services or reboot once.",
                    state
                );
            }

            if (state.IsPortBusy && state.OwningPid == Environment.ProcessId)
            {
                return (true, $"OpenSMB is running on Port {port} and Firewall rule is active.", state);
            }

            return (true, $"Port {port} is free and Firewall rule is active.", state);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to free Port {port}: {ex.Message}", InspectPort445(port));
        }
    }

    public (bool Success, string Message, Port445StateDto State) RestoreWindowsSharing()
    {
        try
        {
            ConfigureServiceStart(SrvNetDriverName, "demand");
            ConfigureServiceStart(Srv2DriverName, "demand");
            ConfigureServiceStart(Srv1DriverName, "demand");
            ConfigureServiceStart(LanmanServiceName, "auto");

            using (var sc = new ServiceController(LanmanServiceName))
            {
                if (sc.Status == ServiceControllerStatus.Stopped)
                {
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                }
            }

            return (true, "Built-in Windows File Sharing (LanmanServer) restored.", InspectPort445());
        }
        catch (Exception ex)
        {
            return (false, $"Failed to restore Windows Sharing: {ex.Message}", InspectPort445());
        }
    }

    private Port445StateDto WaitForPortRelease(int port, int maxWaitMs)
    {
        var sw = Stopwatch.StartNew();
        var state = InspectPort445(port);
        while (state.IsPortBusy && state.OwningPid == 4 && sw.ElapsedMilliseconds < maxWaitMs)
        {
            Thread.Sleep(350);
            state = InspectPort445(port);
        }
        return state;
    }

    private static bool IsStoppedOrMissing(string status) =>
        string.Equals(status, "Stopped", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "NotFound", StringComparison.OrdinalIgnoreCase);

    private static void ConfigureServiceStart(string serviceName, string startMode)
    {
        if (string.Equals(GetServiceStatus(serviceName), "NotFound", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        RunProcess("sc.exe", $"config {serviceName} start= {startMode}");
    }

    private static void DisableAndStopService(string serviceName, TimeSpan timeout)
    {
        var status = GetServiceStatus(serviceName);
        if (string.Equals(status, "NotFound", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ConfigureServiceStart(serviceName, "disabled");

        try
        {
            using var sc = new ServiceController(serviceName);
            if (sc.Status == ServiceControllerStatus.Stopped)
            {
                return;
            }

            if (sc.Status != ServiceControllerStatus.StopPending)
            {
                try
                {
                    sc.Stop();
                }
                catch
                {
                    RunProcess("sc.exe", $"stop {serviceName}");
                }
            }

            try
            {
                sc.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            }
            catch
            {
                // Fallback if kernel driver takes slightly different stop notification path
                RunProcess("sc.exe", $"stop {serviceName}");
                WaitForStoppedPolling(serviceName, 3000);
            }
        }
        catch
        {
            RunProcess("sc.exe", $"stop {serviceName}");
            WaitForStoppedPolling(serviceName, 3000);
        }
    }

    private static void ForceStopServiceTree(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            foreach (var dep in sc.DependentServices)
            {
                try
                {
                    if (dep.Status != ServiceControllerStatus.Stopped)
                    {
                        DisableAndStopService(dep.ServiceName, TimeSpan.FromSeconds(6));
                    }
                }
                catch { }
                finally { dep.Dispose(); }
            }
        }
        catch { }

        RunProcess("net.exe", $"stop {serviceName} /y");
    }

    private static void WaitForStoppedPolling(string serviceName, int maxWaitMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            if (IsStoppedOrMissing(GetServiceStatus(serviceName)))
            {
                return;
            }
            Thread.Sleep(250);
        }
    }

    public void EnsureFirewallRule(int port = 445)
    {
        var check = RunProcess("netsh.exe", $"advfirewall firewall show rule name=\"{FirewallRuleName}\"");
        if (check.ExitCode != 0)
        {
            RunProcess(
                "netsh.exe",
                $"advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=allow protocol=TCP localport={port} profile=private,domain"
            );
        }
    }

    public void EnsureFtpFirewallRules(int ftpPort, int passiveStart, int passiveEnd)
    {
        try
        {
            RunProcess("netsh.exe", $"advfirewall firewall delete rule name=\"{FtpFirewallRuleName}\"");
            string ports = passiveStart <= passiveEnd
                ? $"{ftpPort},{passiveStart}-{passiveEnd}"
                : ftpPort.ToString();
            RunProcess(
                "netsh.exe",
                $"advfirewall firewall add rule name=\"{FtpFirewallRuleName}\" dir=in action=allow protocol=TCP localport={ports} profile=private,domain,public"
            );
        }
        catch
        {
            // Best effort if running without elevation
        }
    }

    public void RemoveFtpFirewallRules()
    {
        try
        {
            RunProcess("netsh.exe", $"advfirewall firewall delete rule name=\"{FtpFirewallRuleName}\"");
        }
        catch
        {
            // Best effort
        }
    }

    private static string GetServiceStatus(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status.ToString();
        }
        catch
        {
            return "NotFound";
        }
    }

    private static int? FindListeningPid(int port)
    {
        var result = RunProcess("netstat.exe", "-ano -p TCP");
        if (result.ExitCode != 0) return null;

        var pattern = new Regex($@"^\s*TCP\s+\S+:{port}\s+\S+\s+LISTENING\s+(\d+)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var match = pattern.Match(result.StdOut);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var pid))
        {
            return pid;
        }

        return null;
    }

    private static string TryGetProcessName(int pid)
    {
        try
        {
            return Process.GetProcessById(pid).ProcessName;
        }
        catch
        {
            return $"PID {pid}";
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, string arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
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

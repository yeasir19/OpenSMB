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
                    (string.Equals(state.LanmanServerStatus, "Stopped", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(state.LanmanServerStatus, "StopPending", StringComparison.OrdinalIgnoreCase)))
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
            // 1. Stop and disable LanmanServer (outbound LanmanWorkstation remains untouched)
            using (var sc = new ServiceController(LanmanServiceName))
            {
                if (sc.Status != ServiceControllerStatus.Stopped &&
                    sc.Status != ServiceControllerStatus.StopPending)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                }
            }

            RunProcess("sc.exe", $"config {LanmanServiceName} start= disabled");

            // 2. Ensure Firewall allows inbound TCP on the configured port
            EnsureFirewallRule(port);

            // 3. Verify if Port 445 is still held by Windows kernel (srv2/srvnet)
            var state = InspectPort445(port);
            if (state.IsPortBusy && state.OwningPid == 4)
            {
                RunProcess("sc.exe", "stop srv2");
                Thread.Sleep(1500);
                state = InspectPort445(port);
            }

            if (state.IsPortBusy && state.OwningPid == 4)
            {
                state.RequiresRebootToFreePort = true;
                return (
                    false,
                    "LanmanServer stopped, but Windows kernel (PID 4 / srvnet) still holds Port 445. Reboot once to release it completely.",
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
            RunProcess("sc.exe", $"config {LanmanServiceName} start= auto");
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

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using OpenSMB.Core.Models;

namespace OpenSMB.Service.Engine;

/// <summary>
/// Queries Windows Storage CIM / DriveInfo asynchronously in the background (with zero extra NuGet packages)
/// to provide drive capacity and basic SMART/physical health summaries per drive letter.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DiskHealthInspector
{
    private readonly object _gate = new();
    private List<DiskHealthDto> _cached = new();
    private DateTimeOffset _lastQueryUtc = DateTimeOffset.MinValue;
    private int _queryInFlight;

    public List<DiskHealthDto> GetCachedOrRefresh(IEnumerable<string> sharePaths)
    {
        var drives = sharePaths
            .Select(TryGetDriveLetter)
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (DateTimeOffset.UtcNow - _lastQueryUtc >= TimeSpan.FromMinutes(5) &&
            Interlocked.CompareExchange(ref _queryInFlight, 1, 0) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var refreshed = QueryAllDrives(drives);
                    lock (_gate)
                    {
                        _cached = refreshed;
                        _lastQueryUtc = DateTimeOffset.UtcNow;
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _queryInFlight, 0);
                }
            });
        }

        lock (_gate)
        {
            if (_cached.Count == 0 && drives.Count > 0)
            {
                // Immediate DriveInfo fallback before async CIM probe finishes
                return drives.Select(d => BuildDriveInfoDto(d, "Checking", "Local Disk")).ToList();
            }
            return _cached.Select(x => new DiskHealthDto
            {
                DriveLetter = x.DriveLetter,
                Model = x.Model,
                HealthStatus = x.HealthStatus,
                TotalBytes = x.TotalBytes,
                FreeBytes = x.FreeBytes
            }).ToList();
        }
    }

    private static List<DiskHealthDto> QueryAllDrives(List<string> preferredDrives)
    {
        var cimMap = QueryWindowsStorageCim();
        var letters = new HashSet<string>(preferredDrives, StringComparer.OrdinalIgnoreCase);
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            letters.Add(d.Name.TrimEnd('\\'));
        }

        var list = new List<DiskHealthDto>();
        foreach (var dl in letters.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var (model, health) = cimMap.TryGetValue(dl, out var hit)
                ? hit
                : ("Local Disk", "Healthy");
            list.Add(BuildDriveInfoDto(dl, health, model));
        }
        return list;
    }

    private static DiskHealthDto BuildDriveInfoDto(string driveLetter, string health, string model)
    {
        long total = 0;
        long free = 0;
        try
        {
            var di = new DriveInfo(driveLetter + "\\");
            if (di.IsReady)
            {
                total = di.TotalSize;
                free = di.AvailableFreeSpace;
            }
        }
        catch { }

        return new DiskHealthDto
        {
            DriveLetter = driveLetter,
            Model = model,
            HealthStatus = health,
            TotalBytes = total,
            FreeBytes = free
        };
    }

    private static Dictionary<string, (string Model, string Health)> QueryWindowsStorageCim()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const string script =
                "$ErrorActionPreference='SilentlyContinue';" +
                "$phys=@{}; Get-PhysicalDisk | ForEach-Object { $phys[[string]$_.DeviceId] = @{ M=$_.FriendlyName; H=[string]$_.HealthStatus } };" +
                "$out=@(); Get-Partition | Where-Object { $_.DriveLetter } | ForEach-Object { " +
                "$dl=([string]$_.DriveLetter).ToUpper()+':'; $dn=[string]$_.DiskNumber; $info=$phys[$dn]; " +
                "if($info){ $out += [PSCustomObject]@{ D=$dl; M=[string]$info.M; H=[string]$info.H } } };" +
                "$out | ConvertTo-Json -Compress";

            var psi = new ProcessStartInfo("powershell.exe")
            {
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return result;
            if (!proc.WaitForExit(4500))
            {
                try { proc.Kill(); } catch { }
                return result;
            }

            var json = proc.StandardOutput.ReadToEnd().Trim();
            if (string.IsNullOrEmpty(json)) return result;

            if (!json.StartsWith('[')) json = "[" + json + "]";
            using var doc = JsonDocument.Parse(json);
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var dl = item.TryGetProperty("D", out var dEl) ? dEl.GetString() : null;
                var m = item.TryGetProperty("M", out var mEl) ? mEl.GetString() : "Local Disk";
                var h = item.TryGetProperty("H", out var hEl) ? hEl.GetString() : "Healthy";
                if (!string.IsNullOrWhiteSpace(dl))
                {
                    result[dl] = (string.IsNullOrWhiteSpace(m) ? "Local Disk" : m!, NormalizeHealth(h));
                }
            }
        }
        catch { }

        return result;
    }

    private static string NormalizeHealth(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Healthy";
        if (raw.Contains("Unhealthy", StringComparison.OrdinalIgnoreCase)) return "Unhealthy";
        if (raw.Contains("Warning", StringComparison.OrdinalIgnoreCase)) return "Warning";
        if (raw.Contains("Healthy", StringComparison.OrdinalIgnoreCase)) return "Healthy";
        return raw.Trim();
    }

    private static string TryGetDriveLetter(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            var root = Path.GetPathRoot(Path.GetFullPath(path.Trim()));
            if (string.IsNullOrWhiteSpace(root) || root.Length < 2 || root[1] != ':') return string.Empty;
            return root[..2].ToUpperInvariant();
        }
        catch
        {
            return string.Empty;
        }
    }
}

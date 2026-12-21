using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenSMB.UI.Services;

public sealed class UpdateCheckResult
{
    public bool IsUpdateAvailable { get; init; }
    public string CurrentVersion { get; init; } = string.Empty;
    public string LatestVersion { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
    public string ReleasePageUrl { get; init; } = string.Empty;
    public string? InstallerUrl { get; init; }
    public string? InstallerFileName { get; init; }
    public long InstallerSizeBytes { get; init; }
    public string? Sha256AssetUrl { get; init; }
    public bool IsSlimPackage { get; init; }
}

public sealed class GitHubUpdaterService
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/yeasir19/OpenSMB/releases/latest";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenSMB-Updater/1.6.1");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static bool HasGlobalDotNet8DesktopRuntime()
    {
        try
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var desktopDir = Path.Combine(programFiles, "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            var netCoreDir = Path.Combine(programFiles, "dotnet", "shared", "Microsoft.NETCore.App");

            bool hasDesktop8 = Directory.Exists(desktopDir) &&
                               Directory.EnumerateDirectories(desktopDir, "8.*").Any();
            bool hasCore8 = Directory.Exists(netCoreDir) &&
                            Directory.EnumerateDirectories(netCoreDir, "8.*").Any();

            return hasDesktop8 && hasCore8;
        }
        catch
        {
            return false;
        }
    }

    public static (string? Name, string? Url, long Size, string? ShaUrl, bool IsSlim) SelectBestInstaller(
        IReadOnlyList<(string Name, string Url, long Size)> exeAssets,
        IReadOnlyDictionary<string, string> shaAssets,
        bool hasGlobalDotNet8Runtime) =>
        SelectBestInstaller(exeAssets, shaAssets, hasGlobalDotNet8Runtime, Environment.Is64BitOperatingSystem);

    public static (string? Name, string? Url, long Size, string? ShaUrl, bool IsSlim) SelectBestInstaller(
        IReadOnlyList<(string Name, string Url, long Size)> exeAssets,
        IReadOnlyDictionary<string, string> shaAssets,
        bool hasGlobalDotNet8Runtime,
        bool is64BitOperatingSystem)
    {
        if (exeAssets.Count == 0)
        {
            return (null, null, 0, null, false);
        }

        string targetArch = is64BitOperatingSystem ? "x64" : "x86";
        string otherArch = is64BitOperatingSystem ? "x86" : "x64";

        var archMatched = exeAssets
            .Where(x => x.Name.Contains(targetArch, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var candidates = archMatched.Count > 0
            ? archMatched
            : exeAssets.Where(x => !x.Name.Contains(otherArch, StringComparison.OrdinalIgnoreCase)).ToList();

        if (candidates.Count == 0)
        {
            candidates = exeAssets.ToList();
        }

        var slimAsset = candidates.FirstOrDefault(x => x.Name.Contains("Slim", StringComparison.OrdinalIgnoreCase));
        var fullAsset = candidates.FirstOrDefault(x => !x.Name.Contains("Slim", StringComparison.OrdinalIgnoreCase));

        var chosen = (hasGlobalDotNet8Runtime && !string.IsNullOrEmpty(slimAsset.Url))
            ? slimAsset
            : (!string.IsNullOrEmpty(fullAsset.Url) ? fullAsset : candidates[0]);

        string? shaUrl = shaAssets.TryGetValue(chosen.Name + ".sha256", out var exactSha)
            ? exactSha
            : shaAssets.Values.FirstOrDefault();

        bool isSlim = chosen.Name.Contains("Slim", StringComparison.OrdinalIgnoreCase);
        return (chosen.Name, chosen.Url, chosen.Size, shaUrl, isSlim);
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(string currentVersionText, CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync(LatestReleaseApiUrl, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;

        var tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
        var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;
        var notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? string.Empty : string.Empty;

        var exeAssets = new List<(string Name, string Url, long Size)>();
        var shaAssets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                var dlUrl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                var size = asset.TryGetProperty("size", out var sEl) ? sEl.GetInt64() : 0;

                if (string.IsNullOrEmpty(dlUrl)) continue;

                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    exeAssets.Add((name, dlUrl, size));
                }
                else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                {
                    shaAssets[name] = dlUrl;
                }
            }
        }

        var (installerName, installerUrl, installerSize, shaUrl, isSlim) =
            SelectBestInstaller(exeAssets, shaAssets, HasGlobalDotNet8DesktopRuntime());

        var currentVerText = FormatVersionDisplay(currentVersionText);
        var latestVerText = string.IsNullOrWhiteSpace(tagName) ? FormatVersionDisplay(tagName) : tagName;
        bool updateAvailable = IsNewerVersion(currentVersionText, tagName);

        return new UpdateCheckResult
        {
            IsUpdateAvailable = updateAvailable,
            CurrentVersion = currentVerText,
            LatestVersion = latestVerText,
            ReleaseNotes = notes,
            ReleasePageUrl = htmlUrl,
            InstallerUrl = installerUrl,
            InstallerFileName = installerName,
            InstallerSizeBytes = installerSize,
            Sha256AssetUrl = shaUrl,
            IsSlimPackage = isSlim
        };
    }

    public async Task<string> DownloadAndVerifyInstallerAsync(
        UpdateCheckResult update,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerUrl))
        {
            throw new InvalidOperationException("No Windows installer (.exe) was found in the latest GitHub release.");
        }

        var updateDir = Path.Combine(Path.GetTempPath(), "OpenSMB-Update");
        Directory.CreateDirectory(updateDir);

        var fileName = string.IsNullOrWhiteSpace(update.InstallerFileName)
            ? "OpenSMB-Setup.exe"
            : Path.GetFileName(update.InstallerFileName);
        var targetPath = Path.Combine(updateDir, fileName);

        using (var resp = await Http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var totalBytes = resp.Content.Headers.ContentLength ?? update.InstallerSizeBytes;

            await using var contentStream = await resp.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long totalRead = 0;
            int read;

            while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                totalRead += read;

                if (totalBytes > 0)
                {
                    progress?.Report(Math.Clamp((double)totalRead / totalBytes * 100.0, 0, 100));
                }
            }
        }

        progress?.Report(100);

        if (!string.IsNullOrWhiteSpace(update.Sha256AssetUrl))
        {
            var shaText = await Http.GetStringAsync(update.Sha256AssetUrl, ct);
            var expectedHash = shaText.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim().ToLowerInvariant();

            if (!string.IsNullOrEmpty(expectedHash) && expectedHash.Length == 64)
            {
                await using var verifyStream = File.OpenRead(targetPath);
                var hashBytes = await SHA256.HashDataAsync(verifyStream, ct);
                var actualHash = Convert.ToHexString(hashBytes).ToLowerInvariant();

                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(targetPath); } catch { }
                    throw new InvalidDataException("Downloaded installer failed SHA-256 integrity verification.");
                }
            }
        }

        return targetPath;
    }

    public static bool IsNewerVersion(string currentRaw, string latestRaw) =>
        CompareVersions(latestRaw, currentRaw) > 0;

    public static int CompareVersions(string leftRaw, string rightRaw)
    {
        var (leftCore, leftPre) = ParseSemVer(leftRaw);
        var (rightCore, rightPre) = ParseSemVer(rightRaw);

        int coreCmp = leftCore.CompareTo(rightCore);
        if (coreCmp != 0) return coreCmp;

        // Stable release (empty prerelease) is always newer than any prerelease of the same core version.
        bool leftIsStable = string.IsNullOrEmpty(leftPre);
        bool rightIsStable = string.IsNullOrEmpty(rightPre);
        if (leftIsStable && rightIsStable) return 0;
        if (leftIsStable) return 1;
        if (rightIsStable) return -1;

        var leftParts = leftPre.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var rightParts = rightPre.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int len = Math.Max(leftParts.Length, rightParts.Length);
        for (int i = 0; i < len; i++)
        {
            if (i >= leftParts.Length) return -1;
            if (i >= rightParts.Length) return 1;

            bool lInt = int.TryParse(leftParts[i], out int li);
            bool rInt = int.TryParse(rightParts[i], out int ri);
            int cmp = (lInt && rInt)
                ? li.CompareTo(ri)
                : string.Compare(leftParts[i], rightParts[i], StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;
        }

        return 0;
    }

    private static (Version Core, string Prerelease) ParseSemVer(string raw)
    {
        var cleaned = (raw ?? string.Empty).Trim().TrimStart('v', 'V');
        var plusIdx = cleaned.IndexOf('+');
        if (plusIdx >= 0) cleaned = cleaned[..plusIdx];

        var dashIdx = cleaned.IndexOf('-');
        string prerelease = string.Empty;
        if (dashIdx >= 0)
        {
            prerelease = cleaned[(dashIdx + 1)..].Trim();
            cleaned = cleaned[..dashIdx];
        }

        var core = Version.TryParse(cleaned, out var ver)
            ? new Version(Math.Max(ver.Major, 0), Math.Max(ver.Minor, 0), Math.Max(ver.Build, 0))
            : new Version(0, 0, 0);
        return (core, prerelease);
    }

    private static string FormatVersionDisplay(string raw)
    {
        var (core, pre) = ParseSemVer(raw);
        var baseStr = $"v{core.Major}.{core.Minor}.{core.Build}";
        return string.IsNullOrEmpty(pre) ? baseStr : $"{baseStr}-{pre}";
    }
}

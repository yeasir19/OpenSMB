using OpenSMB.UI.Services;
using Xunit;

namespace OpenSMB.Tests;

public sealed class UpdaterTests
{
    [Fact]
    public void SelectBestInstaller_PrefersSlimWhenGlobalDotNet8Exists()
    {
        var exes = new List<(string Name, string Url, long Size)>
        {
            ("OpenSMB-Setup.exe", "https://example.com/full.exe", 73_000_000),
            ("OpenSMB-Setup-Slim.exe", "https://example.com/slim.exe", 3_350_000)
        };
        var shas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["OpenSMB-Setup.exe.sha256"] = "https://example.com/full.sha256",
            ["OpenSMB-Setup-Slim.exe.sha256"] = "https://example.com/slim.sha256"
        };

        var (name, url, _, shaUrl, isSlim) = GitHubUpdaterService.SelectBestInstaller(exes, shas, hasGlobalDotNet8Runtime: true);

        Assert.Equal("OpenSMB-Setup-Slim.exe", name);
        Assert.Equal("https://example.com/slim.exe", url);
        Assert.Equal("https://example.com/slim.sha256", shaUrl);
        Assert.True(isSlim);
    }

    [Fact]
    public void SelectBestInstaller_FallsBackToFullWhenGlobalDotNet8Missing()
    {
        var exes = new List<(string Name, string Url, long Size)>
        {
            ("OpenSMB-Setup.exe", "https://example.com/full.exe", 73_000_000),
            ("OpenSMB-Setup-Slim.exe", "https://example.com/slim.exe", 3_350_000)
        };
        var shas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["OpenSMB-Setup.exe.sha256"] = "https://example.com/full.sha256",
            ["OpenSMB-Setup-Slim.exe.sha256"] = "https://example.com/slim.sha256"
        };

        var (name, url, _, shaUrl, isSlim) = GitHubUpdaterService.SelectBestInstaller(exes, shas, hasGlobalDotNet8Runtime: false);

        Assert.Equal("OpenSMB-Setup.exe", name);
        Assert.Equal("https://example.com/full.exe", url);
        Assert.Equal("https://example.com/full.sha256", shaUrl);
        Assert.False(isSlim);
    }
}

using OpenSMB.Core.Models;
using OpenSMB.UI;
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

    [Fact]
    public void UiLayoutPreferences_RoundTripsColumnWidths_AndClampsWindowBounds()
    {
        var cols = new List<ColumnWidthPref>
        {
            new(215.5, System.Windows.Controls.DataGridLengthUnitType.Pixel),
            new(1.5, System.Windows.Controls.DataGridLengthUnitType.Star)
        };

        var json = UiLayoutPreferences.SerializeColumnWidths(cols);
        var restored = UiLayoutPreferences.DeserializeColumnWidths(json);

        Assert.NotNull(restored);
        Assert.Equal(2, restored!.Count);
        Assert.Equal(215.5, restored[0].Value);
        Assert.Equal(System.Windows.Controls.DataGridLengthUnitType.Pixel, restored[0].UnitType);
        Assert.Equal(1.5, restored[1].Value);
        Assert.Equal(System.Windows.Controls.DataGridLengthUnitType.Star, restored[1].UnitType);

        // Partially clipped near screen edge gets clamped completely inside visible virtual screen
        var partialEdge = UiLayoutPreferences.ClampWindowBounds(
            new WindowBoundsPref(500, 400, 1500, 800, true),
            minWidth: 980,
            minHeight: 660,
            virtualLeft: 0,
            virtualTop: 0,
            virtualWidth: 1920,
            virtualHeight: 1080);

        Assert.Equal(980, partialEdge.Width);
        Assert.Equal(660, partialEdge.Height);
        Assert.Equal(940, partialEdge.Left!.Value);
        Assert.Equal(420, partialEdge.Top!.Value);
        Assert.True(partialEdge.IsMaximized);

        // Sentinel / disconnected-monitor off-screen coordinates reset to null (CenterScreen fallback)
        var offScreen = UiLayoutPreferences.ClampWindowBounds(
            new WindowBoundsPref(1160, 750, -32000, -32000, false),
            minWidth: 980,
            minHeight: 660,
            virtualLeft: 0,
            virtualTop: 0,
            virtualWidth: 1920,
            virtualHeight: 1080);

        Assert.Null(offScreen.Left);
        Assert.Null(offScreen.Top);
    }

    [Fact]
    public void ApplyRightClickSelection_WorksForSingleAndExtendedGridsWithoutCrashing()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var items = new[] { "alice", "bob", "charlie" };
                var singleGrid = new System.Windows.Controls.DataGrid
                {
                    SelectionMode = System.Windows.Controls.DataGridSelectionMode.Single,
                    ItemsSource = items,
                    Width = 300,
                    Height = 200
                };
                var extendedGrid = new System.Windows.Controls.DataGrid
                {
                    SelectionMode = System.Windows.Controls.DataGridSelectionMode.Extended,
                    ItemsSource = items,
                    Width = 300,
                    Height = 200
                };

                var host = new System.Windows.Window
                {
                    ShowInTaskbar = false,
                    WindowStyle = System.Windows.WindowStyle.None,
                    Width = 320,
                    Height = 420,
                    Left = -32000,
                    Top = -32000,
                    Content = new System.Windows.Controls.StackPanel
                    {
                        Children = { singleGrid, extendedGrid }
                    }
                };

                host.Show();
                host.UpdateLayout();
                try
                {
                    var sRow0 = (System.Windows.Controls.DataGridRow)singleGrid.ItemContainerGenerator.ContainerFromIndex(0);
                    var sRow1 = (System.Windows.Controls.DataGridRow)singleGrid.ItemContainerGenerator.ContainerFromIndex(1);

                    // Previously crashed with InvalidOperationException in Single mode
                    OpenSMB.UI.MainWindow.ApplyRightClickSelection(singleGrid, sRow0);
                    Assert.Equal("alice", singleGrid.SelectedItem);

                    OpenSMB.UI.MainWindow.ApplyRightClickSelection(singleGrid, sRow1);
                    Assert.Equal("bob", singleGrid.SelectedItem);

                    OpenSMB.UI.MainWindow.ApplyRightClickSelection(singleGrid, null);
                    Assert.Null(singleGrid.SelectedItem);

                    // Extended mode clears multi-select on unselected row click, preserves on selected row click
                    var eRow0 = (System.Windows.Controls.DataGridRow)extendedGrid.ItemContainerGenerator.ContainerFromIndex(0);
                    var eRow1 = (System.Windows.Controls.DataGridRow)extendedGrid.ItemContainerGenerator.ContainerFromIndex(1);
                    var eRow2 = (System.Windows.Controls.DataGridRow)extendedGrid.ItemContainerGenerator.ContainerFromIndex(2);

                    extendedGrid.SelectedItems.Add("alice");
                    extendedGrid.SelectedItems.Add("bob");

                    OpenSMB.UI.MainWindow.ApplyRightClickSelection(extendedGrid, eRow0);
                    Assert.Equal(2, extendedGrid.SelectedItems.Count);

                    OpenSMB.UI.MainWindow.ApplyRightClickSelection(extendedGrid, eRow2);
                    Assert.Single(extendedGrid.SelectedItems);
                    Assert.Equal("charlie", extendedGrid.SelectedItem);
                    Assert.False(eRow1.IsSelected);

                    // Left-clicking inside a row preserves selection; clicking empty DataGrid whitespace deselects
                    singleGrid.SelectedItem = "bob";
                    OpenSMB.UI.MainWindow.ApplyLeftClickEmptyDeselect(singleGrid, sRow1);
                    Assert.Equal("bob", singleGrid.SelectedItem);
                    OpenSMB.UI.MainWindow.ApplyLeftClickEmptyDeselect(singleGrid, singleGrid);
                    Assert.Null(singleGrid.SelectedItem);

                    OpenSMB.UI.MainWindow.ApplyLeftClickEmptyDeselect(extendedGrid, extendedGrid);
                    Assert.Empty(extendedGrid.SelectedItems);
                }
                finally
                {
                    host.Close();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }

    [Fact]
    public void BuildFtpUrl_FormatsHostAndPort()
    {
        Assert.Equal("ftp://192.168.4.6",
            OpenSMB.UI.MainWindow.BuildFtpUrl("192.168.4.6", 21));
        Assert.Equal("ftp://192.168.4.6:2121",
            OpenSMB.UI.MainWindow.BuildFtpUrl(" 192.168.4.6 ", 2121));
        Assert.Equal("ftp://localhost",
            OpenSMB.UI.MainWindow.BuildFtpUrl("   ", 21));
        Assert.Equal("Media_Backup", OpenSMB.UI.MainWindow.SuggestShareName(@"D:\Shares\Media Backup"));
        Assert.Equal("Drive_D", OpenSMB.UI.MainWindow.SuggestShareName(@"D:\"));
    }

    [Fact]
    public void QrCodeGenerator_EncodesSmbUrl_WithValidStructureAndWpfImage()
    {
        var shortMatrix = QrCodeGenerator.Encode("ftp://192.168.4.6:2121");
        int size = shortMatrix.GetLength(0);
        Assert.Equal(size, shortMatrix.GetLength(1));
        Assert.Equal(25, size); // 22 UTF-8 bytes fits Version 2 Level M (28 bytes max)

        // Verify all 3 finder centers & corners are dark, dark module is set, and timing alternates
        Assert.True(shortMatrix[3, 3]);
        Assert.True(shortMatrix[3, size - 4]);
        Assert.True(shortMatrix[size - 4, 3]);
        Assert.True(shortMatrix[size - 8, 8]);
        for (int i = 8; i <= size - 9; i++)
        {
            Assert.Equal(i % 2 == 0, shortMatrix[6, i]);
            Assert.Equal(i % 2 == 0, shortMatrix[i, 6]);
        }

        // Verify Format Information Copy 1 and Copy 2 match bit-for-bit
        bool[] copy1 =
        {
            shortMatrix[0, 8], shortMatrix[1, 8], shortMatrix[2, 8], shortMatrix[3, 8],
            shortMatrix[4, 8], shortMatrix[5, 8], shortMatrix[7, 8], shortMatrix[8, 8],
            shortMatrix[8, 7], shortMatrix[8, 5], shortMatrix[8, 4], shortMatrix[8, 3],
            shortMatrix[8, 2], shortMatrix[8, 1], shortMatrix[8, 0]
        };
        bool[] copy2 =
        {
            shortMatrix[8, size - 1], shortMatrix[8, size - 2], shortMatrix[8, size - 3], shortMatrix[8, size - 4],
            shortMatrix[8, size - 5], shortMatrix[8, size - 6], shortMatrix[8, size - 7], shortMatrix[8, size - 8],
            shortMatrix[size - 7, 8], shortMatrix[size - 6, 8], shortMatrix[size - 5, 8], shortMatrix[size - 4, 8],
            shortMatrix[size - 3, 8], shortMatrix[size - 2, 8], shortMatrix[size - 1, 8]
        };
        Assert.Equal(copy1, copy2);

        // Multi-block QR (Version 5+) also encodes cleanly and renders frozen WPF DrawingImage
        Exception? staEx = null;
        System.Windows.Media.DrawingImage? image = null;
        var thread = new Thread(() =>
        {
            try
            {
                image = QrCodeGenerator.CreateWpfImage("smb://192.168.100.123/My%20Very%20Long%20Media%20Share%20Folder");
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(staEx);
        Assert.NotNull(image);
        Assert.True(image!.IsFrozen);
    }

    [Fact]
    public void BuildOpenFileRows_HidesAncestorRootPaths_AndMapsSmbFtpFtpsProtocols()
    {
        var now = DateTimeOffset.UtcNow;
        var smbSession = new ActiveSessionDto
        {
            ClientEndPoint = "192.168.1.50:54321",
            Username = "alice",
            MachineName = "ALICE-PC",
            Dialect = "SMB30",
            RecentFiles =
            {
                new SessionFileAccessDto { Path = @"\Media", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now },
                new SessionFileAccessDto { Path = @"\Media\Movies", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now },
                new SessionFileAccessDto { Path = @"\Media\Movies\2026", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now },
                new SessionFileAccessDto { Path = @"\Media\Photos", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now },
                new SessionFileAccessDto { Path = @"\Media2", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now }
            }
        };

        var ftpSession = new ActiveSessionDto
        {
            ClientEndPoint = "192.168.1.80:60001",
            Username = "cam1",
            MachineName = "FTP Client",
            Dialect = "FTP",
            RecentFiles =
            {
                new SessionFileAccessDto { Path = @"\Camera\clip.mp4", Access = "Write", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now }
            }
        };

        var ftpsSession = new ActiveSessionDto
        {
            ClientEndPoint = "192.168.1.90:60002",
            Username = "bob",
            MachineName = "FTP Client",
            Dialect = "FTPS",
            RecentFiles =
            {
                new SessionFileAccessDto { Path = @"\Docs\report.pdf", Access = "Read", HandleCount = 0, IsOpen = false, FirstOpenedUtc = now, LastAccessedUtc = now }
            }
        };

        var rows = MainWindow.BuildOpenFileRows(new List<ActiveSessionDto> { smbSession, ftpSession, ftpsSession }, includeClosed: true);
        var paths = rows.Where(r => r.Username == "alice").Select(r => r.DisplayPath).OrderBy(p => p).ToList();

        Assert.Equal(new[] { @"\Media\Movies\2026", @"\Media\Photos", @"\Media2" }, paths);
        Assert.All(rows.Where(r => r.Username == "alice"), r => Assert.Equal("SMB", r.Protocol));
        Assert.Equal("FTP", rows.Single(r => r.Username == "cam1").Protocol);
        Assert.Equal("FTPS", rows.Single(r => r.Username == "bob").Protocol);
    }

    [Fact]
    public void SelectBestInstaller_SelectsMatchingArchitectureForX64AndX86AndLegacyFallback()
    {
        var dualArchAssets = new List<(string Name, string Url, long Size)>
        {
            ("OpenSMB-Setup-x64.exe", "https://example.test/x64.exe", 70_000_000),
            ("OpenSMB-Setup-x64-Slim.exe", "https://example.test/x64-slim.exe", 3_300_000),
            ("OpenSMB-Setup-x86.exe", "https://example.test/x86.exe", 65_000_000),
            ("OpenSMB-Setup-x86-Slim.exe", "https://example.test/x86-slim.exe", 3_200_000)
        };
        var shaAssets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["OpenSMB-Setup-x64.exe.sha256"] = "https://example.test/x64.exe.sha256",
            ["OpenSMB-Setup-x64-Slim.exe.sha256"] = "https://example.test/x64-slim.exe.sha256",
            ["OpenSMB-Setup-x86.exe.sha256"] = "https://example.test/x86.exe.sha256",
            ["OpenSMB-Setup-x86-Slim.exe.sha256"] = "https://example.test/x86-slim.exe.sha256"
        };

        var x64Full = GitHubUpdaterService.SelectBestInstaller(dualArchAssets, shaAssets, hasGlobalDotNet8Runtime: false, is64BitOperatingSystem: true);
        Assert.Equal("OpenSMB-Setup-x64.exe", x64Full.Name);
        Assert.Equal("https://example.test/x64.exe.sha256", x64Full.ShaUrl);
        Assert.False(x64Full.IsSlim);

        var x64Slim = GitHubUpdaterService.SelectBestInstaller(dualArchAssets, shaAssets, hasGlobalDotNet8Runtime: true, is64BitOperatingSystem: true);
        Assert.Equal("OpenSMB-Setup-x64-Slim.exe", x64Slim.Name);
        Assert.True(x64Slim.IsSlim);

        var x86Full = GitHubUpdaterService.SelectBestInstaller(dualArchAssets, shaAssets, hasGlobalDotNet8Runtime: false, is64BitOperatingSystem: false);
        Assert.Equal("OpenSMB-Setup-x86.exe", x86Full.Name);
        Assert.Equal("https://example.test/x86.exe.sha256", x86Full.ShaUrl);
        Assert.False(x86Full.IsSlim);

        var x86Slim = GitHubUpdaterService.SelectBestInstaller(dualArchAssets, shaAssets, hasGlobalDotNet8Runtime: true, is64BitOperatingSystem: false);
        Assert.Equal("OpenSMB-Setup-x86-Slim.exe", x86Slim.Name);
        Assert.True(x86Slim.IsSlim);

        // Falls back cleanly to non-arch legacy release assets
        var legacyAssets = new List<(string Name, string Url, long Size)>
        {
            ("OpenSMB-Setup.exe", "https://example.test/legacy.exe", 69_000_000),
            ("OpenSMB-Setup-Slim.exe", "https://example.test/legacy-slim.exe", 3_200_000)
        };
        var legacyPick = GitHubUpdaterService.SelectBestInstaller(legacyAssets, new Dictionary<string, string>(), hasGlobalDotNet8Runtime: false, is64BitOperatingSystem: false);
        Assert.Equal("OpenSMB-Setup.exe", legacyPick.Name);
    }

    [Fact]
    public void IsNewerVersion_HandlesBetaToStableUpgrade_AndPreventsDowngrade()
    {
        Assert.True(GitHubUpdaterService.IsNewerVersion("v1.6.0-beta.1", "v1.6.0"));
        Assert.True(GitHubUpdaterService.IsNewerVersion("v1.6.0-beta.1", "v1.6.0-beta.2"));
        Assert.True(GitHubUpdaterService.IsNewerVersion("v1.6.0-beta.1", "v1.6.0-rc.1"));
        Assert.True(GitHubUpdaterService.IsNewerVersion("v1.5.9", "v1.6.0"));
        Assert.False(GitHubUpdaterService.IsNewerVersion("v1.6.0", "v1.6.0-beta.1"));
        Assert.False(GitHubUpdaterService.IsNewerVersion("v1.6.0", "v1.6.0"));
        Assert.False(GitHubUpdaterService.IsNewerVersion("v1.6.0-beta.1", "v1.5.9"));
    }

    [Fact]
    public void WindowsStartupManager_BuildsElevatedTrayXml_AndMigratesLegacyRunKey()
    {
        var xml = WindowsStartupManager.BuildLogonTaskXml(
            @"C:\Program Files\OpenSMB\UI\OpenSMB.UI.exe",
            "--minimized",
            @"MYPC\Yeasir");

        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml);
        Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
        Assert.Contains("<Command>C:\\Program Files\\OpenSMB\\UI\\OpenSMB.UI.exe</Command>", xml);
        Assert.Contains("<Arguments>--minimized</Arguments>", xml);

        var testId = Guid.NewGuid().ToString("N");
        var prefsPath = $@"Software\OpenSMB.Test.{testId}";
        var runPath = $@"Software\OpenSMB.RunTest.{testId}";
        var taskExists = false;
        string? registeredXml = null;
        var commands = new List<string>();

        try
        {
            // Simulate legacy v1.6.1 install: StartupConfigured=1 + broken HKCU\Run\OpenSMB entry
            using (var pk = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(prefsPath))
            {
                pk.SetValue(WindowsStartupManager.StartupConfiguredValueName, 1, Microsoft.Win32.RegistryValueKind.DWord);
            }
            using (var rk = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runPath))
            {
                rk.SetValue(WindowsStartupManager.LegacyRunValueName, "\"C:\\Program Files\\OpenSMB\\UI\\OpenSMB.UI.exe\" --minimized");
            }

            var mgr = new WindowsStartupManager(
                prefsPath: prefsPath,
                runPath: runPath,
                runSchtasks: args =>
                {
                    commands.Add(args);
                    if (args.StartsWith("/Create", StringComparison.OrdinalIgnoreCase))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(args, @"/XML\s+""([^""]+)""");
                        registeredXml = m.Success && System.IO.File.Exists(m.Groups[1].Value)
                            ? System.IO.File.ReadAllText(m.Groups[1].Value)
                            : null;
                        taskExists = true;
                        return (0, "SUCCESS", string.Empty);
                    }
                    if (args.StartsWith("/Query", StringComparison.OrdinalIgnoreCase))
                    {
                        return taskExists
                            ? (0, registeredXml ?? string.Empty, string.Empty)
                            : (1, string.Empty, "ERROR: The system cannot find the file specified.");
                    }
                    if (args.StartsWith("/Delete", StringComparison.OrdinalIgnoreCase))
                    {
                        taskExists = false;
                        registeredXml = null;
                        return (0, "SUCCESS", string.Empty);
                    }
                    return (0, string.Empty, string.Empty);
                },
                getProcessPath: () => @"C:\Program Files\OpenSMB\UI\OpenSMB.UI.exe",
                getCurrentUserId: () => @"MYPC\Yeasir");

            Assert.True(mgr.IsEnabled());
            mgr.EnsureConfigured();

            // Legacy Run entry must be removed and replaced with elevated scheduled task
            using (var rkAfter = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runPath))
            {
                Assert.Null(rkAfter?.GetValue(WindowsStartupManager.LegacyRunValueName));
            }
            Assert.True(taskExists);
            Assert.NotNull(registeredXml);
            Assert.Contains("--minimized", registeredXml);
            Assert.True(mgr.IsEnabled());

            // Toggling off removes task and remembers disabled preference across EnsureConfigured
            mgr.SetEnabled(false);
            Assert.False(taskExists);
            Assert.False(mgr.IsEnabled());
            mgr.EnsureConfigured();
            Assert.False(taskExists);
            Assert.False(mgr.IsEnabled());
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(prefsPath, throwOnMissingSubKey: false);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(runPath, throwOnMissingSubKey: false);
        }
    }
}

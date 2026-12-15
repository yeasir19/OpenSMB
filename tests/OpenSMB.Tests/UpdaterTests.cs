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

        // Window larger or off-screen gets clamped safely inside virtual screen
        var clamped = UiLayoutPreferences.ClampWindowBounds(
            new WindowBoundsPref(500, 400, 99999, -500, true),
            minWidth: 980,
            minHeight: 660,
            virtualLeft: 0,
            virtualTop: 0,
            virtualWidth: 1920,
            virtualHeight: 1080);

        Assert.Equal(980, clamped.Width);
        Assert.Equal(660, clamped.Height);
        Assert.InRange(clamped.Left!.Value, -780, 1720);
        Assert.InRange(clamped.Top!.Value, 0, 960);
        Assert.True(clamped.IsMaximized);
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
    public void BuildOpenFileRows_HidesAncestorRootPaths_AndKeepsIndependentOpenFolders()
    {
        var now = DateTimeOffset.UtcNow;
        var session = new ActiveSessionDto
        {
            ClientEndPoint = "192.168.1.50:54321",
            Username = "alice",
            MachineName = "ALICE-PC",
            RecentFiles =
            {
                new SessionFileAccessDto { Path = @"\Media", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now },
                new SessionFileAccessDto { Path = @"\Media\Movies", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now },
                new SessionFileAccessDto { Path = @"\Media\Movies\2026", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now },
                new SessionFileAccessDto { Path = @"\Media\Photos", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now },
                new SessionFileAccessDto { Path = @"\Media2", Access = "Read", HandleCount = 1, IsOpen = true, FirstOpenedUtc = now, LastAccessedUtc = now }
            }
        };

        var rows = MainWindow.BuildOpenFileRows(new List<ActiveSessionDto> { session }, includeClosed: false);
        var paths = rows.Select(r => r.DisplayPath).OrderBy(p => p).ToList();

        Assert.Equal(new[] { @"\Media\Movies\2026", @"\Media\Photos", @"\Media2" }, paths);
    }
}

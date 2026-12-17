using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using OpenSMB.Core.Models;

namespace OpenSMB.Service.Engine;

/// <summary>
/// Manages per-share folder size quota tracking and soft-delete Network Recycle Bin (_Trash)
/// operations plus retention cleanup.
/// </summary>
public sealed class ShareStorageService
{
    public const string TrashFolderName = "_Trash";

    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, long> _shareUsedBytes = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastFullScanUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastTrashPurgeUtc = DateTimeOffset.MinValue;
    private int _scanRunning;

    public ShareStorageService(ILogger logger)
    {
        _logger = logger;
    }

    public long GetUsedBytes(string shareName) =>
        _shareUsedBytes.TryGetValue(shareName, out long bytes) ? Math.Max(0, bytes) : 0;

    public Dictionary<string, long> GetSnapshot() =>
        new(_shareUsedBytes, StringComparer.OrdinalIgnoreCase);

    public void AddBytesDelta(string shareName, long deltaBytes)
    {
        if (deltaBytes == 0 || string.IsNullOrWhiteSpace(shareName)) return;
        _shareUsedBytes.AddOrUpdate(
            shareName,
            Math.Max(0, deltaBytes),
            (_, cur) => Math.Max(0, cur + deltaBytes));
    }

    public static bool IsInsideTrash(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        var clean = relativePath.Trim().Replace('/', '\\').TrimStart('\\');
        return string.Equals(clean, TrashFolderName, StringComparison.OrdinalIgnoreCase) ||
               clean.StartsWith(TrashFolderName + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Moves a share-relative file into &lt;shareRoot&gt;\_Trash\yyyy-MM-dd\&lt;relativePath&gt; instead of deleting it permanently.
    /// Files already inside _Trash are ignored so they delete permanently.
    /// </summary>
    public bool TryMoveFileToTrash(string shareRootPath, string relativePath, out string? trashRelativePath)
    {
        trashRelativePath = null;
        if (string.IsNullOrWhiteSpace(shareRootPath) || string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var cleanRel = relativePath.Trim().Replace('/', '\\').TrimStart('\\');
        if (string.IsNullOrEmpty(cleanRel) || IsInsideTrash(cleanRel))
        {
            return false;
        }

        try
        {
            var rootFull = Path.GetFullPath(shareRootPath);
            var sourceFull = Path.GetFullPath(Path.Combine(rootFull, cleanRel));
            var rootPrefix = rootFull.TrimEnd('\\') + "\\";
            if (!sourceFull.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(sourceFull))
            {
                return false;
            }

            var dateBucket = DateTime.Now.ToString("yyyy-MM-dd");
            var destFull = Path.GetFullPath(Path.Combine(rootFull, TrashFolderName, dateBucket, cleanRel));
            var destDir = Path.GetDirectoryName(destFull);
            if (string.IsNullOrEmpty(destDir)) return false;

            Directory.CreateDirectory(destDir);

            // Preserve original file when name collides in the same day's trash
            if (File.Exists(destFull))
            {
                var stem = Path.GetFileNameWithoutExtension(destFull);
                var ext = Path.GetExtension(destFull);
                destFull = Path.Combine(destDir, $"{stem}_{DateTime.Now:HHmmssfff}{ext}");
            }

            File.Move(sourceFull, destFull);
            trashRelativePath = destFull[rootPrefix.Length..];
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[TRASH] Could not move '{Path}' into _Trash.", cleanRel);
            return false;
        }
    }

    public void TriggerBackgroundMaintenanceIfDue(IReadOnlyList<ShareConfig> shares)
    {
        var now = DateTimeOffset.UtcNow;
        bool needScan = now - _lastFullScanUtc >= TimeSpan.FromSeconds(25);
        bool needPurge = now - _lastTrashPurgeUtc >= TimeSpan.FromHours(1);
        if (!needScan && !needPurge) return;

        if (Interlocked.CompareExchange(ref _scanRunning, 1, 0) != 0) return;

        var shareCopy = shares.Select(s => new ShareConfig
        {
            Name = s.Name,
            LocalPath = s.LocalPath,
            IsEnabled = s.IsEnabled,
            QuotaGb = s.QuotaGb,
            EnableRecycleBin = s.EnableRecycleBin,
            RecycleBinRetentionDays = s.RecycleBinRetentionDays
        }).ToList();

        _ = Task.Run(() =>
        {
            try
            {
                if (needScan)
                {
                    RefreshShareSizes(shareCopy);
                    _lastFullScanUtc = DateTimeOffset.UtcNow;
                }
                if (needPurge)
                {
                    PurgeExpiredTrash(shareCopy, DateTime.UtcNow);
                    _lastTrashPurgeUtc = DateTimeOffset.UtcNow;
                }
            }
            finally
            {
                Interlocked.Exchange(ref _scanRunning, 0);
            }
        });
    }

    public void RefreshShareSizes(IEnumerable<ShareConfig> shares)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var share in shares)
        {
            if (string.IsNullOrWhiteSpace(share.Name) || string.IsNullOrWhiteSpace(share.LocalPath) || !Directory.Exists(share.LocalPath))
            {
                continue;
            }

            var name = share.Name.Trim();
            seen.Add(name);
            try
            {
                long size = ComputeShareUsedBytes(share.LocalPath);
                _shareUsedBytes[name] = size;
            }
            catch
            {
                // Keep prior reading on transient enumeration errors
            }
        }

        foreach (var key in _shareUsedBytes.Keys)
        {
            if (!seen.Contains(key))
            {
                _shareUsedBytes.TryRemove(key, out _);
            }
        }
    }

    public static long ComputeShareUsedBytes(string shareRootPath)
    {
        long total = 0;
        var rootFull = Path.GetFullPath(shareRootPath).TrimEnd('\\');
        var trashPrefix = rootFull + "\\" + TrashFolderName;
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var file in new DirectoryInfo(rootFull).EnumerateFiles("*", opts))
        {
            var dir = file.DirectoryName ?? string.Empty;
            if (string.Equals(dir, trashPrefix, StringComparison.OrdinalIgnoreCase) ||
                dir.StartsWith(trashPrefix + "\\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            total += file.Length;
        }
        return total;
    }

    public int PurgeExpiredTrash(IEnumerable<ShareConfig> shares, DateTime utcNow)
    {
        int removedCount = 0;
        foreach (var share in shares)
        {
            if (!share.EnableRecycleBin || share.RecycleBinRetentionDays <= 0 || string.IsNullOrWhiteSpace(share.LocalPath))
            {
                continue;
            }

            var trashRoot = Path.Combine(share.LocalPath, TrashFolderName);
            if (!Directory.Exists(trashRoot)) continue;

            var cutoff = utcNow.AddDays(-share.RecycleBinRetentionDays);
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true };
                foreach (var file in new DirectoryInfo(trashRoot).EnumerateFiles("*", opts))
                {
                    if (file.LastWriteTimeUtc < cutoff)
                    {
                        try
                        {
                            file.Delete();
                            removedCount++;
                        }
                        catch { }
                    }
                }

                // Clean empty subdirectories inside _Trash bottom-up
                foreach (var dir in Directory.GetDirectories(trashRoot, "*", SearchOption.AllDirectories)
                             .OrderByDescending(d => d.Length))
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        {
                            Directory.Delete(dir, recursive: false);
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[TRASH] Error sweeping expired _Trash files for '{Share}'.", share.Name);
            }
        }

        if (removedCount > 0)
        {
            _logger.LogInformation("[TRASH] Purged {Count} expired file(s) from Network Recycle Bin.", removedCount);
        }

        return removedCount;
    }
}

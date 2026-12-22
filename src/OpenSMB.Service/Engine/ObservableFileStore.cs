using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SMBLibrary;

namespace OpenSMB.Service.Engine;

public sealed class BandwidthBucket
{
    private readonly object _gate = new();
    private long _rateBytesPerSec;
    private double _tokens;
    private long _lastTimestamp = Stopwatch.GetTimestamp();

    public void SetLimitMbPerSec(double mbPerSec)
    {
        long bytesPerSec = mbPerSec > 0 ? (long)(mbPerSec * 1024 * 1024) : 0;
        lock (_gate)
        {
            _rateBytesPerSec = bytesPerSec;
            _tokens = bytesPerSec;
            _lastTimestamp = Stopwatch.GetTimestamp();
        }
    }

    public void Consume(int bytes)
    {
        if (bytes <= 0) return;

        int sleepMs = 0;
        lock (_gate)
        {
            long rate = _rateBytesPerSec;
            if (rate <= 0) return;

            long now = Stopwatch.GetTimestamp();
            double elapsedSec = (double)(now - _lastTimestamp) / Stopwatch.Frequency;
            _lastTimestamp = now;

            _tokens = Math.Min(rate, _tokens + elapsedSec * rate);
            _tokens -= bytes;

            if (_tokens < 0)
            {
                sleepMs = (int)Math.Clamp(-_tokens / rate * 1000.0, 1, 500);
            }
        }

        if (sleepMs > 0)
        {
            Thread.Sleep(sleepMs);
        }
    }
}

public sealed class TransferStats
{
    private long _totalBytesRead;
    private long _totalBytesWritten;

    public BandwidthBucket ReadLimiter { get; } = new();
    public BandwidthBucket WriteLimiter { get; } = new();

    public long TotalBytesRead => Interlocked.Read(ref _totalBytesRead);
    public long TotalBytesWritten => Interlocked.Read(ref _totalBytesWritten);

    public void UpdateLimits(double maxReadMbPerSec, double maxWriteMbPerSec)
    {
        ReadLimiter.SetLimitMbPerSec(maxReadMbPerSec);
        WriteLimiter.SetLimitMbPerSec(maxWriteMbPerSec);
    }

    public void AddRead(int bytes)
    {
        if (bytes > 0)
        {
            Interlocked.Add(ref _totalBytesRead, bytes);
            ReadLimiter.Consume(bytes);
        }
    }

    public void AddWritten(int bytes)
    {
        if (bytes > 0)
        {
            Interlocked.Add(ref _totalBytesWritten, bytes);
            WriteLimiter.Consume(bytes);
        }
    }
}

/// <summary>
/// Wraps an INTFileStore to measure live read/write throughput, enforce optional bandwidth limits,
/// and log file creation, deletion, and rename audit events.
/// </summary>
public sealed class ObservableFileStore : INTFileStore
{
    private const NTStatus StatusNoEasOnFile = (NTStatus)0xC0000052;
    private readonly string _shareName;
    private readonly string _shareRootPath;
    private readonly INTFileStore _inner;
    private readonly TransferStats _stats;
    private readonly Func<long>? _minFreeDiskBytesProvider;
    private readonly Action<string, string, string>? _onFileAccessed;
    private readonly ShareStorageService? _storageService;
    private readonly Func<long>? _maxShareQuotaBytesProvider;
    private readonly Func<bool>? _recycleBinEnabledProvider;
    private readonly Action? _onTransferActivity;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<object, (string Path, string User)> _handles = new();
    private readonly ConcurrentDictionary<object, (string Path, string User)> _pendingSoftDeleteHandles = new();
    private long _lastDiskCheckTick;
    private long _cachedFreeBytes = long.MaxValue;
    private long _lastLowDiskLogTick;
    private long _lastQuotaLogTick;

    public ObservableFileStore(string shareName, INTFileStore inner, TransferStats stats, ILogger logger)
        : this(shareName, string.Empty, inner, stats, null, logger, null)
    {
    }

    public ObservableFileStore(
        string shareName,
        string shareRootPath,
        INTFileStore inner,
        TransferStats stats,
        Func<long>? minFreeDiskBytesProvider,
        ILogger logger,
        Action<string, string, string>? onFileAccessed = null,
        ShareStorageService? storageService = null,
        Func<long>? maxShareQuotaBytesProvider = null,
        Func<bool>? recycleBinEnabledProvider = null,
        Action? onTransferActivity = null)
    {
        _shareName = shareName;
        _shareRootPath = shareRootPath;
        _inner = inner;
        _stats = stats;
        _minFreeDiskBytesProvider = minFreeDiskBytesProvider;
        _onFileAccessed = onFileAccessed;
        _storageService = storageService;
        _maxShareQuotaBytesProvider = maxShareQuotaBytesProvider;
        _recycleBinEnabledProvider = recycleBinEnabledProvider;
        _onTransferActivity = onTransferActivity;
        _logger = logger;
    }

    private bool IsShareQuotaExceeded(long incomingWriteBytes, string operationPath)
    {
        if (_storageService is null || _maxShareQuotaBytesProvider is null) return false;
        long maxBytes = _maxShareQuotaBytesProvider();
        if (maxBytes <= 0) return false;

        long usedBytes = _storageService.GetUsedBytes(_shareName);
        if (usedBytes + incomingWriteBytes <= maxBytes) return false;

        long now = Environment.TickCount64;
        long prevLog = Interlocked.Read(ref _lastQuotaLogTick);
        if (now - prevLog >= 10000 && Interlocked.CompareExchange(ref _lastQuotaLogTick, now, prevLog) == prevLog)
        {
            _logger.LogWarning(
                "[QUOTA] Blocked write to \\{Share}\\{Path} — folder quota ({QuotaGb:0.0} GB) exceeded (used {UsedGb:0.00} GB).",
                _shareName,
                (operationPath ?? string.Empty).TrimStart('\\', '/'),
                maxBytes / (1024d * 1024 * 1024),
                usedBytes / (1024d * 1024 * 1024));
        }
        return true;
    }

    private bool IsDiskSpaceTooLow(long incomingWriteBytes, string operationPath)
    {
        long minBytes = _minFreeDiskBytesProvider?.Invoke() ?? 0;
        if (minBytes <= 0 || string.IsNullOrWhiteSpace(_shareRootPath))
        {
            return false;
        }

        try
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref _lastDiskCheckTick);
            long freeBytes = Interlocked.Read(ref _cachedFreeBytes);

            if (now - last > 500 || freeBytes - incomingWriteBytes < minBytes + (32L * 1024 * 1024))
            {
                var root = Path.GetPathRoot(_shareRootPath);
                if (!string.IsNullOrWhiteSpace(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady)
                    {
                        freeBytes = drive.AvailableFreeSpace;
                        Interlocked.Exchange(ref _cachedFreeBytes, freeBytes);
                        Interlocked.Exchange(ref _lastDiskCheckTick, now);
                    }
                }
            }

            if (freeBytes - incomingWriteBytes < minBytes)
            {
                long prevLog = Interlocked.Read(ref _lastLowDiskLogTick);
                if (now - prevLog >= 10000 && Interlocked.CompareExchange(ref _lastLowDiskLogTick, now, prevLog) == prevLog)
                {
                    double minGb = minBytes / (1024d * 1024 * 1024);
                    double freeGb = freeBytes / (1024d * 1024 * 1024);
                    _logger.LogWarning(
                        "[DISK] Blocked write to \\{Share}\\{Path} — drive free space ({FreeGb:0.0} GB) is below {MinGb:0} GB protection limit.",
                        _shareName,
                        (operationPath ?? string.Empty).TrimStart('\\', '/'),
                        freeGb,
                        minGb);
                }

                return true;
            }
        }
        catch
        {
            // Never fail I/O because DriveInfo lookup threw unexpectedly
        }

        return false;
    }

    public NTStatus CreateFile(
        out object handle,
        out FileStatus fileStatus,
        string path,
        AccessMask desiredAccess,
        SMBLibrary.FileAttributes fileAttributes,
        ShareAccess shareAccess,
        CreateDisposition createDisposition,
        CreateOptions createOptions,
        SecurityContext securityContext)
    {
        bool requestsWrite =
            createDisposition is CreateDisposition.FILE_CREATE
                or CreateDisposition.FILE_OVERWRITE
                or CreateDisposition.FILE_OVERWRITE_IF
                or CreateDisposition.FILE_SUPERSEDE ||
            desiredAccess.HasFlag(AccessMask.GENERIC_WRITE) ||
            ((uint)desiredAccess & 0x00000006u) != 0; // FILE_WRITE_DATA | FILE_APPEND_DATA

        bool recycleBinActive = _storageService is not null && _recycleBinEnabledProvider?.Invoke() == true;
        bool isInsideTrash = ShareStorageService.IsInsideTrash(path);

        if (recycleBinActive && isInsideTrash)
        {
            handle = null!;
            fileStatus = FileStatus.FILE_DOES_NOT_EXIST;
            return NTStatus.STATUS_OBJECT_NAME_NOT_FOUND;
        }

        if (requestsWrite && (IsDiskSpaceTooLow(0, path) || IsShareQuotaExceeded(0, path)))
        {
            handle = null!;
            fileStatus = FileStatus.FILE_DOES_NOT_EXIST;
            return NTStatus.STATUS_DISK_FULL;
        }

        bool interceptDeleteOnClose =
            recycleBinActive &&
            createOptions.HasFlag(CreateOptions.FILE_DELETE_ON_CLOSE) &&
            !isInsideTrash &&
            !IsMacMetadataOrTempPath(path);
        var effectiveOptions = interceptDeleteOnClose
            ? (createOptions & ~CreateOptions.FILE_DELETE_ON_CLOSE)
            : createOptions;

        var effectivePath = NormalizeNtfsStreamPath(path, out bool isMacStream);

        var status = _inner.CreateFile(
            out handle,
            out fileStatus,
            effectivePath,
            desiredAccess,
            fileAttributes,
            shareAccess,
            createDisposition,
            effectiveOptions,
            securityContext);

        // macOS Finder crashes with Error -36 (and triggers SMBLibrary's compound READ(EOF)->CLOSE failure)
        // when opening an existing empty 0-byte :AFP_AfpInfo / Apple metadata stream for read.
        // Treat empty leftover macOS ADS streams as absent so Finder continues cleanly.
        if (status == NTStatus.STATUS_SUCCESS &&
            handle is not null &&
            isMacStream &&
            !requestsWrite &&
            createDisposition == CreateDisposition.FILE_OPEN &&
            IsEmptyStreamHandle(handle))
        {
            _inner.CloseFile(handle);
            handle = null!;
            fileStatus = FileStatus.FILE_DOES_NOT_EXIST;
            return NTStatus.STATUS_OBJECT_NAME_NOT_FOUND;
        }

        if (status == NTStatus.STATUS_SUCCESS && handle is not null)
        {
            var user = string.IsNullOrWhiteSpace(securityContext?.UserName) ? "(Unknown)" : securityContext.UserName;
            var cleanPath = (path ?? string.Empty).TrimStart('\\', '/');
            _handles[handle] = (cleanPath, user);

            if (interceptDeleteOnClose)
            {
                _pendingSoftDeleteHandles[handle] = (cleanPath, user);
            }

            if (_onFileAccessed is not null)
            {
                var displayPath = string.IsNullOrEmpty(cleanPath) ? $"\\{_shareName}" : $"\\{_shareName}\\{cleanPath}";
                bool hasRead = desiredAccess.HasFlag(AccessMask.GENERIC_READ) ||
                               ((uint)desiredAccess & 0x00000001u) != 0 ||
                               !requestsWrite;
                string accessLabel = (hasRead && requestsWrite) ? "Read/Write" : requestsWrite ? "Write" : "Read";
                _onFileAccessed(displayPath, accessLabel, user);
            }

            if (fileStatus is FileStatus.FILE_CREATED or FileStatus.FILE_OVERWRITTEN or FileStatus.FILE_SUPERSEDED)
            {
                _logger.LogInformation("[FILE] {Action} \\{Share}\\{Path} by {User}", fileStatus, _shareName, cleanPath, user);
            }
        }

        return status;
    }

    public NTStatus CloseFile(object handle)
    {
        if (handle is not null)
        {
            _handles.TryRemove(handle, out _);
        }

        var status = _inner.CloseFile(handle!);

        if (handle is not null &&
            _pendingSoftDeleteHandles.TryRemove(handle, out var delInfo) &&
            _storageService is not null &&
            !string.IsNullOrWhiteSpace(_shareRootPath))
        {
            long deletedLen = 0;
            try
            {
                var fullSrc = Path.Combine(_shareRootPath, delInfo.Path.TrimStart('\\', '/'));
                if (File.Exists(fullSrc)) deletedLen = new FileInfo(fullSrc).Length;
            }
            catch { }

            if (_storageService.TryMoveFileToTrash(_shareRootPath, delInfo.Path, out var trashPath))
            {
                if (deletedLen > 0) _storageService.AddBytesDelta(_shareName, -deletedLen);
                _logger.LogInformation("[TRASH] Moved \\{Share}\\{Path} -> \\{Share}\\{TrashPath} by {User}",
                    _shareName, delInfo.Path, _shareName, trashPath, delInfo.User);
            }
        }

        return status;
    }

    public NTStatus ReadFile(out byte[] data, object handle, long offset, int maxCount)
    {
        var status = _inner.ReadFile(out data, handle, offset, maxCount);
        if ((status == NTStatus.STATUS_SUCCESS || status == NTStatus.STATUS_END_OF_FILE) && data is { Length: > 0 })
        {
            _stats.AddRead(data.Length);
            _onTransferActivity?.Invoke();
        }

        return status;
    }

    public NTStatus WriteFile(out int numberOfBytesWritten, object handle, long offset, byte[] data)
    {
        var relPath = _handles.TryGetValue(handle, out var hInfo) ? hInfo.Path : string.Empty;
        if (_recycleBinEnabledProvider?.Invoke() == true && ShareStorageService.IsInsideTrash(relPath))
        {
            numberOfBytesWritten = 0;
            return NTStatus.STATUS_ACCESS_DENIED;
        }
        if (data is { Length: > 0 } && (IsDiskSpaceTooLow(data.Length, relPath) || IsShareQuotaExceeded(data.Length, relPath)))
        {
            numberOfBytesWritten = 0;
            return NTStatus.STATUS_DISK_FULL;
        }

        var status = _inner.WriteFile(out numberOfBytesWritten, handle, offset, data);
        if (status == NTStatus.STATUS_SUCCESS && numberOfBytesWritten > 0)
        {
            _stats.AddWritten(numberOfBytesWritten);
            _storageService?.AddBytesDelta(_shareName, numberOfBytesWritten);
            _onTransferActivity?.Invoke();
        }

        return status;
    }

    public NTStatus SetFileInformation(object handle, FileInformation information)
    {
        if (handle is not null &&
            _recycleBinEnabledProvider?.Invoke() == true &&
            _handles.TryGetValue(handle, out var trashCheckInfo) &&
            ShareStorageService.IsInsideTrash(trashCheckInfo.Path))
        {
            if ((information is FileDispositionInformation d && d.DeletePending) ||
                information is FileRenameInformationType1 or FileRenameInformationType2)
            {
                return NTStatus.STATUS_ACCESS_DENIED;
            }
        }

        if (information is FileDispositionInformation dispInfo &&
            handle is not null &&
            _storageService is not null &&
            _recycleBinEnabledProvider?.Invoke() == true &&
            _handles.TryGetValue(handle, out var hInfo) &&
            !string.IsNullOrWhiteSpace(_shareRootPath) &&
            !ShareStorageService.IsInsideTrash(hInfo.Path) &&
            !IsMacMetadataOrTempPath(hInfo.Path))
        {
            var localTarget = Path.Combine(_shareRootPath, hInfo.Path.TrimStart('\\', '/'));
            if (File.Exists(localTarget))
            {
                if (dispInfo.DeletePending)
                {
                    _pendingSoftDeleteHandles[handle] = hInfo;
                }
                else
                {
                    _pendingSoftDeleteHandles.TryRemove(handle, out _);
                }
                return NTStatus.STATUS_SUCCESS;
            }
        }

        var status = _inner.SetFileInformation(handle, information);
        if (information is FileFullEAInformation &&
            status is NTStatus.STATUS_INVALID_INFO_CLASS or NTStatus.STATUS_NOT_SUPPORTED or NTStatus.STATUS_INVALID_DEVICE_REQUEST)
        {
            // NTDirectoryFileSystem cannot set EAs via NtSetInformationFile; acknowledge gracefully so macOS Finder copies do not abort with Error -36.
            return NTStatus.STATUS_SUCCESS;
        }
        if (status == NTStatus.STATUS_SUCCESS && handle is not null && _handles.TryGetValue(handle, out var info))
        {
            if (information is FileDispositionInformation disp && disp.DeletePending)
            {
                _logger.LogInformation("[FILE] Deleted \\{Share}\\{Path} by {User}", _shareName, info.Path, info.User);
            }
            else if (information is FileRenameInformationType2 ren2)
            {
                _logger.LogInformation("[FILE] Renamed \\{Share}\\{OldPath} -> {NewPath} by {User}", _shareName, info.Path, ren2.FileName, info.User);
            }
            else if (information is FileRenameInformationType1 ren1)
            {
                _logger.LogInformation("[FILE] Renamed \\{Share}\\{OldPath} -> {NewPath} by {User}", _shareName, info.Path, ren1.FileName, info.User);
            }
        }

        return status;
    }

    public NTStatus FlushFileBuffers(object handle) => _inner.FlushFileBuffers(handle);
    public NTStatus LockFile(object handle, long byteOffset, long length, bool exclusiveLock) => _inner.LockFile(handle, byteOffset, length, exclusiveLock);
    public NTStatus UnlockFile(object handle, long byteOffset, long length) => _inner.UnlockFile(handle, byteOffset, length);
    public NTStatus QueryDirectory(out List<QueryDirectoryFileInformation> result, object handle, string fileName, FileInformationClass informationClass)
    {
        var status = _inner.QueryDirectory(out result, handle, fileName, informationClass);
        if (_recycleBinEnabledProvider?.Invoke() == true &&
            result is { Count: > 0 } &&
            handle is not null &&
            _handles.TryGetValue(handle, out var dirInfo) &&
            string.IsNullOrEmpty(dirInfo.Path))
        {
            result.RemoveAll(entry => string.Equals(GetDirectoryEntryName(entry), ShareStorageService.TrashFolderName, StringComparison.OrdinalIgnoreCase));
        }

        return status;
    }

    private static string? GetDirectoryEntryName(QueryDirectoryFileInformation entry) => entry switch
    {
        FileIdBothDirectoryInformation e => e.FileName,
        FileBothDirectoryInformation e => e.FileName,
        FileFullDirectoryInformation e => e.FileName,
        FileDirectoryInformation e => e.FileName,
        FileIdFullDirectoryInformation e => e.FileName,
        FileNamesInformation e => e.FileName,
        _ => null
    };
    public NTStatus GetFileInformation(out FileInformation result, object handle, FileInformationClass informationClass)
    {
        var status = _inner.GetFileInformation(out result, handle, informationClass);
        if (informationClass == FileInformationClass.FileFullEaInformation &&
            status is NTStatus.STATUS_INVALID_INFO_CLASS or NTStatus.STATUS_NOT_SUPPORTED or NTStatus.STATUS_NOT_IMPLEMENTED)
        {
            result = null!;
            return StatusNoEasOnFile;
        }

        if (status == NTStatus.STATUS_SUCCESS &&
            informationClass == FileInformationClass.FileStreamInformation &&
            result is FileStreamInformation streamInfo)
        {
            streamInfo.Entries.RemoveAll(e => e.StreamSize == 0 && IsMacStreamEntryName(e.StreamName));
            foreach (var entry in streamInfo.Entries)
            {
                if (!string.IsNullOrEmpty(entry.StreamName) && entry.StreamName.Contains('\uF022'))
                {
                    entry.StreamName = entry.StreamName.Replace('\uF022', ':');
                }
            }
        }

        return status;
    }

    public NTStatus GetFileSystemInformation(out FileSystemInformation result, FileSystemInformationClass informationClass)
    {
        var status = _inner.GetFileSystemInformation(out result, informationClass);
        if (status == NTStatus.STATUS_SUCCESS &&
            informationClass == FileSystemInformationClass.FileFsAttributeInformation &&
            result is FileFsAttributeInformation attrInfo)
        {
            // NTDirectoryFileSystem cannot query/set Extended Attributes or Security Descriptors, and
            // advertising NamedStreams causes macOS Finder to use NTFS ADS (:AFP_AfpInfo / :com.apple.metadata:*)
            // which trigger 0-byte READ EOF compound Close failures and invalid-colon errors (-36).
            // Masking NamedStreams switches macOS cleanly to regular AppleDouble (._*) files.
            attrInfo.FileSystemAttributes &= ~(
                FileSystemAttributes.SupportsExtendedAttributes |
                FileSystemAttributes.PersistentACLs |
                FileSystemAttributes.NamedStreams);
        }

        return status;
    }

    public NTStatus SetFileSystemInformation(FileSystemInformation information) => _inner.SetFileSystemInformation(information);
    public NTStatus GetSecurityInformation(out SecurityDescriptor result, object handle, SecurityInformation securityInformation) => _inner.GetSecurityInformation(out result, handle, securityInformation);
    public NTStatus SetSecurityInformation(object handle, SecurityInformation securityInformation, SecurityDescriptor securityDescriptor)
    {
        var status = _inner.SetSecurityInformation(handle, securityInformation, securityDescriptor);
        if (status is NTStatus.STATUS_INVALID_DEVICE_REQUEST or NTStatus.STATUS_NOT_SUPPORTED)
        {
            return NTStatus.STATUS_SUCCESS;
        }

        return status;
    }

    private bool IsEmptyStreamHandle(object handle)
    {
        try
        {
            if (_inner.GetFileInformation(out var info, handle, FileInformationClass.FileNetworkOpenInformation) == NTStatus.STATUS_SUCCESS &&
                info is FileNetworkOpenInformation netInfo)
            {
                return netInfo.EndOfFile == 0;
            }
            if (_inner.GetFileInformation(out var stdInfoObj, handle, FileInformationClass.FileStandardInformation) == NTStatus.STATUS_SUCCESS &&
                stdInfoObj is FileStandardInformation stdInfo)
            {
                return stdInfo.EndOfFile == 0;
            }
        }
        catch { }

        return false;
    }

    private static string NormalizeNtfsStreamPath(string? path, out bool isMacMetadataStream)
    {
        isMacMetadataStream = false;
        if (string.IsNullOrEmpty(path))
        {
            return path ?? string.Empty;
        }

        int lastSlash = path.LastIndexOfAny(new[] { '\\', '/' });
        int colonIdx = path.IndexOf(':', lastSlash + 1);
        if (colonIdx < 0)
        {
            return path;
        }

        string basePart = path[..colonIdx];
        string streamPart = path[(colonIdx + 1)..];
        string typeSuffix = string.Empty;

        foreach (var knownSuffix in new[] { ":$DATA", ":$INDEX_ALLOCATION", ":$EA" })
        {
            if (streamPart.EndsWith(knownSuffix, StringComparison.OrdinalIgnoreCase))
            {
                typeSuffix = streamPart[^knownSuffix.Length..];
                streamPart = streamPart[..^knownSuffix.Length];
                break;
            }
        }

        isMacMetadataStream = IsMacStreamName(streamPart);
        if (!streamPart.Contains(':'))
        {
            return path;
        }

        return $"{basePart}:{streamPart.Replace(':', '\uF022')}{typeSuffix}";
    }

    private static bool IsMacStreamName(string? streamBody)
    {
        if (string.IsNullOrWhiteSpace(streamBody))
        {
            return false;
        }

        return streamBody.Equals("AFP_AfpInfo", StringComparison.OrdinalIgnoreCase) ||
               streamBody.Equals("AFP_Resource", StringComparison.OrdinalIgnoreCase) ||
               streamBody.StartsWith("com.apple.", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMacStreamEntryName(string? entryStreamName)
    {
        if (string.IsNullOrWhiteSpace(entryStreamName))
        {
            return false;
        }

        var trimmed = entryStreamName.TrimStart(':');
        int endColon = trimmed.IndexOf(':');
        var body = endColon >= 0 ? trimmed[..endColon] : trimmed;
        return IsMacStreamName(body);
    }

    private static bool IsMacMetadataOrTempPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Replace('/', '\\').TrimStart('\\');
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.Equals(".TemporaryItems", StringComparison.OrdinalIgnoreCase) ||
                part.Equals(".Trashes", StringComparison.OrdinalIgnoreCase) ||
                part.Equals(".fseventsd", StringComparison.OrdinalIgnoreCase) ||
                part.Equals(".Spotlight-V100", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var leaf = parts[^1];
        return leaf.StartsWith("._", StringComparison.Ordinal) ||
               leaf.StartsWith(".smbdelete", StringComparison.OrdinalIgnoreCase) ||
               leaf.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase);
    }
    public NTStatus NotifyChange(out object ioRequest, object handle, NotifyChangeFilter completionFilter, bool watchTree, int outputBufferSize, OnNotifyChangeCompleted onNotifyChangeCompleted, object context) =>
        _inner.NotifyChange(out ioRequest, handle, completionFilter, watchTree, outputBufferSize, onNotifyChangeCompleted, context);
    public NTStatus Cancel(object ioRequest) => _inner.Cancel(ioRequest);
    public NTStatus DeviceIOControl(object handle, uint ctlCode, byte[] input, out byte[] output, int maxOutputLength) =>
        _inner.DeviceIOControl(handle, ctlCode, input, out output, maxOutputLength);
}

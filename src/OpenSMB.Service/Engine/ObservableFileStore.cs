using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SMBLibrary;

namespace OpenSMB.Service.Engine;

public sealed class TransferStats
{
    private long _totalBytesRead;
    private long _totalBytesWritten;

    public long TotalBytesRead => Interlocked.Read(ref _totalBytesRead);
    public long TotalBytesWritten => Interlocked.Read(ref _totalBytesWritten);

    public void AddRead(long bytes)
    {
        if (bytes > 0) Interlocked.Add(ref _totalBytesRead, bytes);
    }

    public void AddWritten(long bytes)
    {
        if (bytes > 0) Interlocked.Add(ref _totalBytesWritten, bytes);
    }
}

/// <summary>
/// Wraps an INTFileStore to measure live read/write throughput and log file creation, deletion, and rename audit events.
/// </summary>
public sealed class ObservableFileStore : INTFileStore
{
    private readonly string _shareName;
    private readonly INTFileStore _inner;
    private readonly TransferStats _stats;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<object, (string Path, string User)> _handles = new();

    public ObservableFileStore(string shareName, INTFileStore inner, TransferStats stats, ILogger logger)
    {
        _shareName = shareName;
        _inner = inner;
        _stats = stats;
        _logger = logger;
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
        var status = _inner.CreateFile(
            out handle,
            out fileStatus,
            path,
            desiredAccess,
            fileAttributes,
            shareAccess,
            createDisposition,
            createOptions,
            securityContext);

        if (status == NTStatus.STATUS_SUCCESS && handle is not null)
        {
            var user = string.IsNullOrWhiteSpace(securityContext?.UserName) ? "(Unknown)" : securityContext.UserName;
            var cleanPath = (path ?? string.Empty).TrimStart('\\', '/');
            _handles[handle] = (cleanPath, user);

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

        return _inner.CloseFile(handle!);
    }

    public NTStatus ReadFile(out byte[] data, object handle, long offset, int maxCount)
    {
        var status = _inner.ReadFile(out data, handle, offset, maxCount);
        if ((status == NTStatus.STATUS_SUCCESS || status == NTStatus.STATUS_END_OF_FILE) && data is { Length: > 0 })
        {
            _stats.AddRead(data.Length);
        }

        return status;
    }

    public NTStatus WriteFile(out int numberOfBytesWritten, object handle, long offset, byte[] data)
    {
        var status = _inner.WriteFile(out numberOfBytesWritten, handle, offset, data);
        if (status == NTStatus.STATUS_SUCCESS && numberOfBytesWritten > 0)
        {
            _stats.AddWritten(numberOfBytesWritten);
        }

        return status;
    }

    public NTStatus SetFileInformation(object handle, FileInformation information)
    {
        var status = _inner.SetFileInformation(handle, information);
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
    public NTStatus QueryDirectory(out List<QueryDirectoryFileInformation> result, object handle, string fileName, FileInformationClass informationClass) => _inner.QueryDirectory(out result, handle, fileName, informationClass);
    public NTStatus GetFileInformation(out FileInformation result, object handle, FileInformationClass informationClass) => _inner.GetFileInformation(out result, handle, informationClass);
    public NTStatus GetFileSystemInformation(out FileSystemInformation result, FileSystemInformationClass informationClass) => _inner.GetFileSystemInformation(out result, informationClass);
    public NTStatus SetFileSystemInformation(FileSystemInformation information) => _inner.SetFileSystemInformation(information);
    public NTStatus GetSecurityInformation(out SecurityDescriptor result, object handle, SecurityInformation securityInformation) => _inner.GetSecurityInformation(out result, handle, securityInformation);
    public NTStatus SetSecurityInformation(object handle, SecurityInformation securityInformation, SecurityDescriptor securityDescriptor) => _inner.SetSecurityInformation(handle, securityInformation, securityDescriptor);
    public NTStatus NotifyChange(out object ioRequest, object handle, NotifyChangeFilter completionFilter, bool watchTree, int outputBufferSize, OnNotifyChangeCompleted onNotifyChangeCompleted, object context) =>
        _inner.NotifyChange(out ioRequest, handle, completionFilter, watchTree, outputBufferSize, onNotifyChangeCompleted, context);
    public NTStatus Cancel(object ioRequest) => _inner.Cancel(ioRequest);
    public NTStatus DeviceIOControl(object handle, uint ctlCode, byte[] input, out byte[] output, int maxOutputLength) =>
        _inner.DeviceIOControl(handle, ctlCode, input, out output, maxOutputLength);
}

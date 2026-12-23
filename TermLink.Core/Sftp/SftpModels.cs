namespace TermLink.Core.Sftp;

/// <summary>远端目录项。</summary>
public sealed class SftpEntryInfo
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool IsDirectory { get; init; }
    public bool IsSymlink { get; init; }
    public long Size { get; init; }
    /// <summary>修改时间（Unix 毫秒）。</summary>
    public long Modified { get; init; }
    /// <summary>ls 风格权限串，如 drwxr-xr-x。</summary>
    public string Permissions { get; init; } = "";
}

public sealed class SftpListResult
{
    public string Path { get; init; } = "";
    public List<SftpEntryInfo> Entries { get; init; } = new();
}

public sealed class SftpRemoveFailure
{
    public string Path { get; init; } = "";
    public string Error { get; init; } = "";
}

public sealed class SftpRemoveResult
{
    public int Removed { get; init; }
    public List<SftpRemoveFailure> Failed { get; init; } = new();
}

/// <summary>一次上传/下载任务的状态快照。</summary>
public sealed class SftpTransferInfo
{
    public string TransferId { get; init; } = "";
    public string ConnectionId { get; init; } = "";
    /// <summary>upload | download</summary>
    public string Direction { get; init; } = "";
    public string FileName { get; init; } = "";
    public string LocalPath { get; init; } = "";
    public string RemotePath { get; init; } = "";
    /// <summary>queued | transferring | done | failed | canceled</summary>
    public string State { get; init; } = "";
    public long TransferredBytes { get; init; }
    public long TotalBytes { get; init; }
    public string? Error { get; init; }
    public long CreatedAt { get; init; }
}

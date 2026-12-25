using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using TermLink.Core.Sessions;
using TermLink.Core.Ssh;

namespace TermLink.Core.Sftp;

/// <summary>
/// SFTP 服务：按 SSH 连接管理 SFTP 通道，提供目录浏览、文件操作与上传/下载传输队列。
/// 所有阻塞网络操作由调用方放到后台线程执行（桥接层使用 Task.Run）。
/// </summary>
public sealed class SftpService : IDisposable
{
    private const int ProgressIntervalMs = 100;
    private const int MaxHistory = 100;

    private readonly SshConnectionManager _ssh;
    private Func<string, SftpClient?>? _externalClientFactory;
    private readonly object _gate = new();
    private readonly Dictionary<string, SftpSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SftpTransfer> _transfers = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>传输进度（节流推送）。</summary>
    public event Action<SftpTransferInfo>? TransferProgress;

    /// <summary>传输结束：done / failed / canceled。</summary>
    public event Action<SftpTransferInfo>? TransferCompleted;

    public SftpService(SshConnectionManager ssh)
    {
        _ssh = ssh;
        _ssh.StateChanged += OnSshStateChanged;
    }

    /// <summary>
    /// 注册外部 SFTP 客户端提供方（如 AI Agent 的远程执行会话）：
    /// 当 connectionId 不属于 SSH 终端连接时，由提供方按需创建并返回已连接的 SftpClient；返回 null 表示不存在。
    /// </summary>
    public void RegisterExternalClientFactory(Func<string, SftpClient?> factory)
    {
        _externalClientFactory = factory;
    }

    private void OnSshStateChanged(SshStateEvent e)
    {
        if (e.State is "disconnected" or "failed")
            CloseConnection(e.ConnectionId);
    }

    /// <summary>打开（或复用）SFTP 通道，返回远端初始目录（家目录）。</summary>
    public string Open(string connectionId)
    {
        SftpSession session = EnsureSession(connectionId);
        string home = session.Client.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(home))
            home = "/";
        return NormalizeRemotePath(home);
    }

    public SftpListResult List(string connectionId, string? path)
    {
        SftpSession session = EnsureSession(connectionId);
        string target = NormalizeRemotePath(path, session.Client.WorkingDirectory);
        return WithGate(session, () =>
        {
            var files = new List<ISftpFile>();
            foreach (ISftpFile file in session.Client.ListDirectory(target))
            {
                if (file.Name is "." or "..")
                    continue;
                files.Add(file);
            }

            // 符号链接是否为目录需要额外 stat；并发查询避免逐个串行往返拖慢目录打开
            var linkIsDir = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
            List<ISftpFile> links = files.Where(f => f.IsSymbolicLink).ToList();
            if (links.Count > 0)
            {
                Parallel.ForEach(
                    links,
                    new ParallelOptions { MaxDegreeOfParallelism = 8 },
                    file =>
                    {
                        string fullPath = CombineRemotePath(target, file.Name);
                        try
                        {
                            linkIsDir[fullPath] = session.Client.GetAttributes(fullPath).IsDirectory;
                        }
                        catch
                        {
                            // 断链或权限不足时按非目录处理
                            linkIsDir[fullPath] = false;
                        }
                    });
            }

            var entries = new List<SftpEntryInfo>(files.Count);
            foreach (ISftpFile file in files)
            {
                string fullPath = CombineRemotePath(target, file.Name);
                bool isDir = file.IsDirectory;
                bool isLink = file.IsSymbolicLink;
                if (isLink && linkIsDir.TryGetValue(fullPath, out bool linkDir))
                    isDir = linkDir;
                entries.Add(new SftpEntryInfo
                {
                    Name = file.Name,
                    Path = fullPath,
                    IsDirectory = isDir,
                    IsSymlink = isLink,
                    Size = isDir ? 0 : file.Length,
                    Modified = ToUnixMs(file.LastWriteTimeUtc),
                    Permissions = FormatPermissions(file, isDir, isLink),
                });
            }
            entries.Sort((a, b) =>
            {
                if (a.IsDirectory != b.IsDirectory)
                    return a.IsDirectory ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return new SftpListResult { Path = target, Entries = entries };
        });
    }

    public void Mkdir(string connectionId, string path)
    {
        SftpSession session = EnsureSession(connectionId);
        string target = NormalizeRemotePath(path, session.Client.WorkingDirectory);
        if (target == "/")
            throw new InvalidOperationException("目录名不能为空");
        WithGate(session, () =>
        {
            if (session.Client.Exists(target))
                throw new InvalidOperationException($"已存在同名文件或目录：{FileNameOf(target)}");
            session.Client.CreateDirectory(target);
            return true;
        });
    }

    public void Rename(string connectionId, string path, string newPath)
    {
        SftpSession session = EnsureSession(connectionId);
        string source = NormalizeRemotePath(path, session.Client.WorkingDirectory);
        string target = NormalizeRemotePath(newPath, session.Client.WorkingDirectory);
        if (source == target)
            return;
        if (target == "/")
            throw new InvalidOperationException("目标路径不能为空");
        WithGate(session, () =>
        {
            if (session.Client.Exists(target))
                throw new InvalidOperationException($"目标已存在：{FileNameOf(target)}");
            session.Client.RenameFile(source, target);
            return true;
        });
    }

    public SftpRemoveResult Remove(string connectionId, IReadOnlyList<string> paths, bool recursive)
    {
        SftpSession session = EnsureSession(connectionId);
        return WithGate(session, () =>
        {
            int removed = 0;
            var failed = new List<SftpRemoveFailure>();
            foreach (string raw in paths)
            {
                string target = NormalizeRemotePath(raw, session.Client.WorkingDirectory);
                if (target == "/")
                {
                    failed.Add(new SftpRemoveFailure { Path = target, Error = "不能删除根目录" });
                    continue;
                }
                try
                {
                    if (!session.Client.Exists(target))
                        throw new InvalidOperationException("文件或目录不存在");
                    if (IsSymbolicLinkAt(session.Client, target))
                    {
                        session.Client.DeleteFile(target);
                    }
                    else
                    {
                        SftpFileAttributes attrs = session.Client.GetAttributes(target);
                        if (attrs.IsDirectory)
                        {
                            if (!recursive)
                                session.Client.DeleteDirectory(target);
                            else
                                DeleteDirectoryRecursive(session.Client, target);
                        }
                        else
                        {
                            session.Client.DeleteFile(target);
                        }
                    }
                    removed++;
                }
                catch (Exception ex)
                {
                    failed.Add(new SftpRemoveFailure { Path = target, Error = CleanError(ex) });
                }
            }
            return new SftpRemoveResult { Removed = removed, Failed = failed };
        });
    }

    /// <summary>启动上传任务，立即返回 transferId，进度通过事件推送。</summary>
    public string StartUpload(string connectionId, string localPath, string remotePath, bool overwrite)
    {
        if (!File.Exists(localPath))
            throw new FileNotFoundException("本地文件不存在", localPath);
        SftpSession session = EnsureSession(connectionId);
        string remote = NormalizeRemotePath(remotePath, session.Client.WorkingDirectory);
        if (!overwrite && WithGate(session, () => session.Client.Exists(remote)))
            throw new InvalidOperationException($"远端已存在同名文件：{FileNameOf(remote)}");
        long total = new FileInfo(localPath).Length;
        SftpTransfer transfer = CreateTransfer(connectionId, "upload", FileNameOf(localPath), localPath, remote, total);
        _ = Task.Run(() => RunUploadAsync(transfer, session, overwrite));
        return transfer.Id;
    }

    /// <summary>启动下载任务，立即返回 transferId，进度通过事件推送。</summary>
    public string StartDownload(string connectionId, string remotePath, string localPath)
    {
        SftpSession session = EnsureSession(connectionId);
        string remote = NormalizeRemotePath(remotePath, session.Client.WorkingDirectory);
        SftpFileAttributes attrs = WithGate(session, () => session.Client.GetAttributes(remote));
        if (attrs.IsDirectory)
            throw new InvalidOperationException("暂不支持下载文件夹");
        SftpTransfer transfer = CreateTransfer(connectionId, "download", FileNameOf(remote), localPath, remote, attrs.Size);
        _ = Task.Run(() => RunDownloadAsync(transfer, session));
        return transfer.Id;
    }

    public bool CancelTransfer(string transferId)
    {
        SftpTransfer? transfer;
        lock (_gate)
            _transfers.TryGetValue(transferId, out transfer);
        if (transfer is null || transfer.State is "done" or "failed" or "canceled")
            return false;
        try
        {
            transfer.Cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public List<SftpTransferInfo> ListTransfers(string? connectionId)
    {
        lock (_gate)
        {
            return _transfers.Values
                .Where(t => connectionId is null || t.ConnectionId == connectionId)
                .OrderByDescending(t => t.CreatedAt)
                .Select(Snapshot)
                .ToList();
        }
    }

    /// <summary>关闭某条 SSH 连接对应的 SFTP 通道，并取消其进行中的传输。</summary>
    public void CloseConnection(string connectionId)
    {
        SftpSession? session;
        List<SftpTransfer> active;
        lock (_gate)
        {
            _sessions.Remove(connectionId, out session);
            active = _transfers.Values
                .Where(t => t.ConnectionId == connectionId && t.State is "queued" or "transferring")
                .ToList();
        }
        foreach (SftpTransfer transfer in active)
        {
            try { transfer.Cts.Cancel(); } catch { }
        }
        if (session is not null)
        {
            try { session.Client.Disconnect(); } catch { }
            try { session.Client.Dispose(); } catch { }
        }
    }

    private async Task RunUploadAsync(SftpTransfer transfer, SftpSession session, bool overwrite)
    {
        SetState(transfer, "transferring");
        RaiseProgress(transfer);
        try
        {
            await using var stream = new FileStream(
                transfer.LocalPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                useAsync: true);
            var progress = new UploadProgress(this, transfer);
            await session.Client.UploadFileAsync(stream, transfer.RemotePath, overwrite, progress, transfer.Cts.Token)
                .ConfigureAwait(false);
            SetTransferred(transfer, transfer.TotalBytes);
            SetState(transfer, "done");
            RaiseCompleted(transfer);
        }
        catch (Exception ex) when (transfer.Cts.IsCancellationRequested || ex is OperationCanceledException)
        {
            try { session.Client.DeleteFile(transfer.RemotePath); } catch { }
            SetState(transfer, "canceled");
            RaiseCompleted(transfer);
        }
        catch (Exception ex)
        {
            try { session.Client.DeleteFile(transfer.RemotePath); } catch { }
            FailTransfer(transfer, ex);
        }
    }

    private async Task RunDownloadAsync(SftpTransfer transfer, SftpSession session)
    {
        SetState(transfer, "transferring");
        RaiseProgress(transfer);
        bool created = false;
        try
        {
            string? dir = Path.GetDirectoryName(transfer.LocalPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            await using (var stream = new FileStream(
                transfer.LocalPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                created = true;
                var progress = new DownloadProgress(this, transfer);
                await session.Client.DownloadFileAsync(transfer.RemotePath, stream, progress, transfer.Cts.Token)
                    .ConfigureAwait(false);
            }
            SetTransferred(transfer, transfer.TotalBytes);
            SetState(transfer, "done");
            RaiseCompleted(transfer);
        }
        catch (Exception ex) when (transfer.Cts.IsCancellationRequested || ex is OperationCanceledException)
        {
            if (created)
                TryDeleteLocal(transfer.LocalPath);
            SetState(transfer, "canceled");
            RaiseCompleted(transfer);
        }
        catch (Exception ex)
        {
            if (created)
                TryDeleteLocal(transfer.LocalPath);
            FailTransfer(transfer, ex);
        }
    }

    private void FailTransfer(SftpTransfer transfer, Exception ex)
    {
        lock (_gate)
        {
            transfer.Error = CleanError(ex);
        }
        SetState(transfer, "failed");
        RaiseCompleted(transfer);
    }

    private static void TryDeleteLocal(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 清理半成品失败忽略
        }
    }

    private SftpTransfer CreateTransfer(
        string connectionId,
        string direction,
        string fileName,
        string localPath,
        string remotePath,
        long totalBytes)
    {
        var transfer = new SftpTransfer
        {
            Id = IdGen.New("xfer"),
            ConnectionId = connectionId,
            Direction = direction,
            FileName = fileName,
            LocalPath = localPath,
            RemotePath = remotePath,
            State = "queued",
            TotalBytes = Math.Max(0, totalBytes),
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        lock (_gate)
        {
            PruneHistoryLocked();
            _transfers[transfer.Id] = transfer;
        }
        return transfer;
    }

    private void PruneHistoryLocked()
    {
        if (_transfers.Count < MaxHistory)
            return;
        List<string> finished = _transfers.Values
            .Where(t => t.State is "done" or "failed" or "canceled")
            .OrderBy(t => t.CreatedAt)
            .Select(t => t.Id)
            .ToList();
        foreach (string id in finished.Take(Math.Max(1, _transfers.Count - MaxHistory + 1)))
        {
            _transfers.Remove(id, out SftpTransfer? removed);
            removed?.Cts.Dispose();
        }
    }

    private void SetState(SftpTransfer transfer, string state)
    {
        lock (_gate)
            transfer.State = state;
    }

    private void SetTransferred(SftpTransfer transfer, long bytes)
    {
        lock (_gate)
            transfer.TransferredBytes = Math.Max(0, bytes);
    }

    private void ReportProgress(SftpTransfer transfer, long transferred)
    {
        long now = Environment.TickCount64;
        long total;
        lock (_gate)
        {
            if (transfer.State != "transferring")
                return;
            total = transfer.TotalBytes;
            bool isFinal = total > 0 && transferred >= total;
            if (!isFinal && now - transfer.LastProgressAt < ProgressIntervalMs)
                return;
            transfer.LastProgressAt = now;
            transfer.TransferredBytes = Math.Clamp(transferred, 0, total > 0 ? total : transferred);
        }
        TransferProgress?.Invoke(Snapshot(transfer));
    }

    private void RaiseProgress(SftpTransfer transfer) => TransferProgress?.Invoke(Snapshot(transfer));

    private void RaiseCompleted(SftpTransfer transfer) => TransferCompleted?.Invoke(Snapshot(transfer));

    private SftpTransferInfo Snapshot(SftpTransfer t)
    {
        lock (_gate)
        {
            return new SftpTransferInfo
            {
                TransferId = t.Id,
                ConnectionId = t.ConnectionId,
                Direction = t.Direction,
                FileName = t.FileName,
                LocalPath = t.LocalPath,
                RemotePath = t.RemotePath,
                State = t.State,
                TransferredBytes = t.TransferredBytes,
                TotalBytes = t.TotalBytes,
                Error = t.Error,
                CreatedAt = t.CreatedAt,
            };
        }
    }

    private SftpSession EnsureSession(string connectionId)
    {
        SftpSession? stale = null;
        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SftpService));
            if (_sessions.TryGetValue(connectionId, out SftpSession? existing))
            {
                if (existing.Client.IsConnected)
                    return existing;
                _sessions.Remove(connectionId);
                stale = existing;
            }
        }
        if (stale is not null)
        {
            try { stale.Client.Dispose(); } catch { }
        }

        SftpClient? client = null;
        if (_ssh.HasConnection(connectionId))
        {
            client = _ssh.CreateSftpClient(connectionId);
        }
        else
        {
            client = _externalClientFactory?.Invoke(connectionId);
            if (client is null)
                throw new InvalidOperationException("SSH 连接不存在或已断开");
        }
        var created = new SftpSession(client);
        lock (_gate)
        {
            if (_disposed)
            {
                created.Client.Dispose();
                throw new ObjectDisposedException(nameof(SftpService));
            }
            if (_sessions.TryGetValue(connectionId, out SftpSession? winner))
            {
                created.Client.Dispose();
                return winner;
            }
            _sessions[connectionId] = created;
            return created;
        }
    }

    private static T WithGate<T>(SftpSession session, Func<T> action)
    {
        session.Gate.Wait();
        try
        {
            return action();
        }
        finally
        {
            session.Gate.Release();
        }
    }

    private static void DeleteDirectoryRecursive(SftpClient client, string dir)
    {
        foreach (ISftpFile file in client.ListDirectory(dir))
        {
            if (file.Name is "." or "..")
                continue;
            if (file.IsSymbolicLink)
            {
                client.DeleteFile(file.FullName);
            }
            else if (file.IsDirectory)
            {
                DeleteDirectoryRecursive(client, file.FullName);
            }
            else
            {
                client.DeleteFile(file.FullName);
            }
        }
        client.DeleteDirectory(dir);
    }

    private static bool IsSymbolicLinkAt(SftpClient client, string path)
    {
        string parent = ParentRemotePath(path);
        string name = FileNameOf(path);
        try
        {
            foreach (ISftpFile file in client.ListDirectory(parent))
            {
                if (file.Name == name)
                    return file.IsSymbolicLink;
            }
        }
        catch
        {
            // 无法读取父目录时按普通路径处理
        }
        return false;
    }

    public static string NormalizeRemotePath(string? path, string? home = null)
    {
        string p = (path ?? "").Trim().Replace('\\', '/');
        if (p.Length == 0 || p == "~")
            p = string.IsNullOrWhiteSpace(home) ? "/" : home;
        else if (p.StartsWith("~/", StringComparison.Ordinal))
            p = CombineRemotePath(string.IsNullOrWhiteSpace(home) ? "/" : home, p[2..]);
        else if (p.StartsWith("~", StringComparison.Ordinal))
            p = "/";

        string[] parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            if (part == ".")
                continue;
            if (part == "..")
            {
                if (stack.Count > 0)
                    stack.RemoveAt(stack.Count - 1);
                continue;
            }
            stack.Add(part);
        }
        return "/" + string.Join('/', stack);
    }

    public static string CombineRemotePath(string basePath, string name)
    {
        string trimmed = basePath.TrimEnd('/');
        return trimmed + "/" + name.TrimStart('/');
    }

    public static string ParentRemotePath(string path)
    {
        string normalized = NormalizeRemotePath(path);
        int index = normalized.LastIndexOf('/');
        if (index <= 0)
            return "/";
        return normalized[..index];
    }

    public static string FileNameOf(string path)
    {
        string normalized = path.Replace('\\', '/').TrimEnd('/');
        int index = normalized.LastIndexOf('/');
        return index >= 0 ? normalized[(index + 1)..] : normalized;
    }

    private static string FormatPermissions(ISftpFile file, bool isDirectory, bool isSymlink)
    {
        Span<char> chars = stackalloc char[10];
        chars[0] = isSymlink ? 'l' : isDirectory ? 'd' : '-';
        chars[1] = file.OwnerCanRead ? 'r' : '-';
        chars[2] = file.OwnerCanWrite ? 'w' : '-';
        chars[3] = file.OwnerCanExecute ? 'x' : '-';
        chars[4] = file.GroupCanRead ? 'r' : '-';
        chars[5] = file.GroupCanWrite ? 'w' : '-';
        chars[6] = file.GroupCanExecute ? 'x' : '-';
        chars[7] = file.OthersCanRead ? 'r' : '-';
        chars[8] = file.OthersCanWrite ? 'w' : '-';
        chars[9] = file.OthersCanExecute ? 'x' : '-';
        return new string(chars);
    }

    private static long ToUnixMs(DateTime utc)
    {
        DateTime value = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return new DateTimeOffset(value).ToUnixTimeMilliseconds();
    }

    private static string CleanError(Exception ex)
    {
        string message = string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : ex.Message;
        return message.Replace("\r", " ").Replace("\n", " ").Trim();
    }

    public void Dispose()
    {
        _ssh.StateChanged -= OnSshStateChanged;
        List<SftpSession> sessions;
        List<SftpTransfer> transfers;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            sessions = _sessions.Values.ToList();
            _sessions.Clear();
            transfers = _transfers.Values.ToList();
            _transfers.Clear();
        }
        foreach (SftpTransfer transfer in transfers)
        {
            try { transfer.Cts.Cancel(); } catch { }
        }
        foreach (SftpSession session in sessions)
        {
            try { session.Client.Disconnect(); } catch { }
            try { session.Client.Dispose(); } catch { }
        }
    }

    private sealed class SftpSession
    {
        public SftpSession(SftpClient client)
        {
            Client = client;
        }

        public SftpClient Client { get; }
        public SemaphoreSlim Gate { get; } = new(1, 1);
    }

    private sealed class SftpTransfer
    {
        public string Id { get; init; } = "";
        public string ConnectionId { get; init; } = "";
        public string Direction { get; init; } = "";
        public string FileName { get; init; } = "";
        public string LocalPath { get; init; } = "";
        public string RemotePath { get; init; } = "";
        public string State { get; set; } = "queued";
        public long TransferredBytes { get; set; }
        public long TotalBytes { get; init; }
        public string? Error { get; set; }
        public long CreatedAt { get; init; }
        public long LastProgressAt { get; set; }
        public CancellationTokenSource Cts { get; } = new();
    }

    private sealed class UploadProgress : IProgress<UploadFileProgressReport>
    {
        private readonly SftpService _owner;
        private readonly SftpTransfer _transfer;

        public UploadProgress(SftpService owner, SftpTransfer transfer)
        {
            _owner = owner;
            _transfer = transfer;
        }

        public void Report(UploadFileProgressReport value) =>
            _owner.ReportProgress(_transfer, Convert.ToInt64(value.TotalBytesUploaded));
    }

    private sealed class DownloadProgress : IProgress<DownloadFileProgressReport>
    {
        private readonly SftpService _owner;
        private readonly SftpTransfer _transfer;

        public DownloadProgress(SftpService owner, SftpTransfer transfer)
        {
            _owner = owner;
            _transfer = transfer;
        }

        public void Report(DownloadFileProgressReport value) =>
            _owner.ReportProgress(_transfer, Convert.ToInt64(value.TotalBytesDownloaded));
    }
}

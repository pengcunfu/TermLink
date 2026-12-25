using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using TermLink.Core.Sessions;
using TermLink.Core.Sftp;
using TermLink.Core.Ssh;
using TermLink.Core.Vault;

namespace TermLink.Core.Agent;

/// <summary>
/// AI 运维 Agent 管理器：为每个服务器会话准备工作目录，在本地 ConPTY 中启动 Claude Code CLI，
/// 并通过本地命名管道为 Claude 提供复用 TermLink SSH 凭据的远程执行能力。
/// </summary>
public sealed class AgentTerminalManager : IDisposable
{
    private sealed class Entry
    {
        public required string ConnectionId { get; init; }
        public required string SshSessionId { get; init; }
        public required string WorkspaceDir { get; init; }
        public required ConPtySession Pty { get; init; }
        public required AgentRemoteSession Remote { get; init; }
    }

    private const int DefaultCols = 120;
    private const int DefaultRows = 36;

    private readonly SshConnectionManager _ssh;
    private readonly SessionStore _sessions;
    private readonly VaultService _vault;
    private readonly string _agentsRoot;
    private readonly AgentBridgeServer _bridge;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _byConnection = new(StringComparer.Ordinal);
    // 令牌按服务器会话分配：同一服务器同时开多个 Agent 标签时共用令牌，关闭其中一个不影响其他标签
    private readonly Dictionary<string, string> _tokenBySession = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sessionByToken = new(StringComparer.Ordinal);
    private int _disposed;

    public AgentTerminalManager(
        SshConnectionManager ssh,
        SessionStore sessions,
        VaultService vault,
        SftpService? sftp = null,
        string? agentsRoot = null)
    {
        _ssh = ssh;
        _sessions = sessions;
        _vault = vault;
        _agentsRoot = agentsRoot ?? AppPaths.AgentsDirectory;
        string pipeName = "termlink-agent-" + Environment.ProcessId + "-"
            + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        _bridge = new AgentBridgeServer(pipeName, HandlePipeRequestAsync);
        _bridge.Start();
        // 让 SFTP 面板也能绑定到 AI Agent 标签的连接：按需用同一会话凭据建立 SFTP 通道
        sftp?.RegisterExternalClientFactory(connectionId => Find(connectionId)?.Remote.CreateSftpClient());
    }

    /// <summary>Agent 终端输出（后台线程回调，UTF-8 字节流）。</summary>
    public event Action<AgentDataEvent>? DataReceived;

    /// <summary>Agent 终端状态变化：connected / disconnected / failed。</summary>
    public event Action<AgentStateEvent>? StateChanged;

    /// <summary>Agent 通过 termlink-remote 完成一次远端操作（命令/上传/下载）后触发。</summary>
    public event Action<AgentCommandRecord>? CommandRecorded;

    public string PipeName => _bridge.PipeName;

    public int ActiveCount
    {
        get
        {
            lock (_gate)
                return _byConnection.Count;
        }
    }

    /// <summary>为指定服务器会话打开 Agent 终端（必要时创建/更新工作目录），返回连接 ID。</summary>
    public AgentOpenResult Open(Session session, string? claudePath, string? extraArgs, int cols, int rows)
    {
        Session current = _sessions.Get(session.Id) ?? session;
        if (string.IsNullOrWhiteSpace(current.Host))
            throw new InvalidOperationException("会话未填写主机地址");
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(AgentTerminalManager));

        ClaudeCommand command = ClaudeCli.Resolve(claudePath, extraArgs);
        string commandLine = ClaudeCli.ComposeCommandLine(command);

        string connectionId = IdGen.New("agentconn");
        string token;
        lock (_gate)
        {
            if (!_tokenBySession.TryGetValue(current.Id, out string? existing))
            {
                existing = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
                _tokenBySession[current.Id] = existing;
                _sessionByToken[existing] = current.Id;
            }
            token = existing;
        }
        string workspaceDir = AgentWorkspace.Prepare(
            Path.Combine(_agentsRoot, current.Id), current, _sessions, _bridge.PipeName, token);

        string binDir = Path.Combine(workspaceDir, ".termlink", "bin");
        string? path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["TERM"] = "xterm-256color",
            ["COLORTERM"] = "truecolor",
            ["TERMLINK_AGENT"] = "1",
            ["TERMLINK_AGENT_SESSION"] = current.Id,
            ["TERMLINK_AGENT_WORKSPACE"] = workspaceDir,
            ["PATH"] = binDir + ";" + path,
        };

        short c = (short)Math.Clamp(cols > 0 ? cols : DefaultCols, 2, 500);
        short r = (short)Math.Clamp(rows > 0 ? rows : DefaultRows, 1, 300);
        var remote = new AgentRemoteSession(_ssh, _sessions, _vault, connectionId, current.Id);
        Entry? entry;
        try
        {
            // 与 OnPtyExit 共用 _gate：保证进程早退时条目已经登记，不会丢失退出状态
            lock (_gate)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    throw new ObjectDisposedException(nameof(AgentTerminalManager));
                ConPtySession pty = ConPtySession.Start(
                    connectionId,
                    commandLine,
                    workspaceDir,
                    c,
                    r,
                    env,
                    data => RaiseData(connectionId, data),
                    exitCode => OnPtyExit(connectionId, exitCode));
                entry = new Entry
                {
                    ConnectionId = connectionId,
                    SshSessionId = current.Id,
                    WorkspaceDir = workspaceDir,
                    Pty = pty,
                    Remote = remote,
                };
                _byConnection[connectionId] = entry;
            }
        }
        catch
        {
            remote.Dispose();
            throw;
        }

        RaiseState(connectionId, current.Id, "connected", null);
        return new AgentOpenResult
        {
            ConnectionId = connectionId,
            WorkspaceDir = workspaceDir,
            Title = "AI · " + (string.IsNullOrWhiteSpace(current.Name) ? current.Host : current.Name),
        };
    }

    public bool Write(string connectionId, byte[] data)
    {
        Entry? entry = Find(connectionId);
        if (entry is null)
            return false;
        entry.Pty.Write(data);
        return true;
    }

    public bool WriteText(string connectionId, string text, string? encodingName = null)
    {
        Entry? entry = Find(connectionId);
        if (entry is null)
            return false;
        Encoding encoding = SshConnectionManager.ResolveEncoding(encodingName);
        entry.Pty.Write(encoding.GetBytes(text));
        return true;
    }

    public bool Resize(string connectionId, int cols, int rows)
    {
        Entry? entry = Find(connectionId);
        if (entry is null || cols <= 0 || rows <= 0)
            return false;
        entry.Pty.Resize((short)cols, (short)rows);
        return true;
    }

    /// <summary>Agent 终端输出量由 ConPTY 伪控制台自身节流，这里只需确认连接存在。</summary>
    public bool Acknowledge(string connectionId, long bytes) => Find(connectionId) is not null;

    public bool Disconnect(string connectionId)
    {
        Entry? entry;
        lock (_gate)
        {
            if (!_byConnection.Remove(connectionId, out entry))
                return false;
        }
        CleanupEntry(entry);
        return true;
    }

    private Entry? Find(string connectionId)
    {
        lock (_gate)
            return _byConnection.TryGetValue(connectionId, out Entry? entry) ? entry : null;
    }

    private void OnPtyExit(string connectionId, int exitCode)
    {
        Entry? entry;
        lock (_gate)
        {
            if (!_byConnection.Remove(connectionId, out entry))
                return;
        }
        RaiseState(connectionId, entry.SshSessionId, "disconnected", $"Claude Code 已退出（退出码 {exitCode}）");
        CleanupEntry(entry);
    }

    private static void CleanupEntry(Entry entry)
    {
        _ = Task.Run(() =>
        {
            try { entry.Remote.Dispose(); } catch { }
            try { entry.Pty.Dispose(); } catch { }
        });
    }

    private async Task<AgentPipeResponse> HandlePipeRequestAsync(AgentPipeRequest request)
    {
        Entry? entry;
        lock (_gate)
        {
            entry = null;
            if (!string.IsNullOrEmpty(request.Token)
                && _sessionByToken.TryGetValue(request.Token, out string? sessionId))
            {
                entry = _byConnection.Values.FirstOrDefault(e =>
                    string.Equals(e.SshSessionId, sessionId, StringComparison.Ordinal));
            }
        }
        if (entry is null)
            return AgentPipeResponse.Fail("Agent 令牌无效或会话已关闭，请从 TermLink 重新打开该服务器的 AI 运维");

        long started = Stopwatch.GetTimestamp();
        AgentPipeResponse response;
        try
        {
            response = await DispatchPipeRequestAsync(entry, request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            response = AgentPipeResponse.Fail(ex.Message);
        }
        RecordCommand(entry, request, response, started);
        return response;
    }

    private async Task<AgentPipeResponse> DispatchPipeRequestAsync(Entry entry, AgentPipeRequest request)
    {
        switch (request.Action)
        {
            case "exec":
            {
                string command = request.Command ?? "";
                if (string.IsNullOrWhiteSpace(command))
                    return AgentPipeResponse.Fail("缺少要执行的命令");
                return await entry.Remote.ExecuteAsync(command, request.TimeoutSec).ConfigureAwait(false);
            }
            case "upload":
            {
                if (!TryResolveWorkspacePath(entry.WorkspaceDir, request.LocalPath, out string local, out string? error))
                    return AgentPipeResponse.Fail(error!);
                if (string.IsNullOrWhiteSpace(request.RemotePath))
                    return AgentPipeResponse.Fail("缺少远端路径");
                string message = await entry.Remote.UploadAsync(local, request.RemotePath).ConfigureAwait(false);
                return AgentPipeResponse.Success(0, message + "\n", "");
            }
            case "download":
            {
                if (string.IsNullOrWhiteSpace(request.RemotePath))
                    return AgentPipeResponse.Fail("缺少远端路径");
                if (!TryResolveWorkspacePath(entry.WorkspaceDir, request.LocalPath, out string local, out string? error))
                    return AgentPipeResponse.Fail(error!);
                string message = await entry.Remote.DownloadAsync(request.RemotePath, local).ConfigureAwait(false);
                return AgentPipeResponse.Success(0, message + "\n", "");
            }
            case "info":
                return AgentPipeResponse.Success(0, BuildInfo(entry), "");
            default:
                return AgentPipeResponse.Fail($"未知操作：{request.Action}");
        }
    }

    private void RecordCommand(Entry entry, AgentPipeRequest request, AgentPipeResponse response, long startedTimestamp)
    {
        string action = request.Action ?? "";
        if (action is not ("exec" or "upload" or "download"))
            return;
        var record = new AgentCommandRecord
        {
            Id = IdGen.New("cmd"),
            SessionId = entry.SshSessionId,
            Action = action,
            Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            DurationMs = (long)Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds,
            Command = action == "exec" ? request.Command : null,
            LocalPath = action is "upload" or "download" ? request.LocalPath : null,
            RemotePath = action is "upload" or "download" ? request.RemotePath : null,
            ExitCode = response.ExitCode,
            Ok = response.Ok,
            Stdout = response.Stdout,
            Stderr = response.Stderr,
            Error = response.Error,
        };
        try
        {
            AgentHistory.Append(entry.WorkspaceDir, record);
        }
        catch
        {
            // 记录持久化失败不影响命令执行结果
        }
        try
        {
            CommandRecorded?.Invoke(record);
        }
        catch
        {
            // 订阅方异常不影响命令执行结果
        }
    }

    /// <summary>读取某会话最近的 Agent 命令执行记录（最新在前）。</summary>
    public List<AgentCommandRecord> GetHistory(string sessionId, int limit = 200)
    {
        return AgentHistory.Read(ResolveWorkspaceDir(sessionId), limit);
    }

    public bool ClearHistory(string sessionId)
    {
        AgentHistory.Clear(ResolveWorkspaceDir(sessionId));
        return true;
    }

    /// <summary>返回会话对应的 AI 工作目录（不保证已存在）。</summary>
    public string GetWorkspaceDirectory(string sessionId) => ResolveWorkspaceDir(sessionId);

    /// <summary>列出 AI 工作目录（或其子目录）下的文件与文件夹；隐藏内部目录 .termlink / .claude。</summary>
    public AgentWorkspaceListing ListWorkspace(string sessionId, string? relativePath = null)
    {
        string root = ResolveWorkspaceDir(sessionId);
        string rel = NormalizeRelativePath(relativePath);
        string dir = ResolveWorkspaceChild(root, rel);
        var listing = new AgentWorkspaceListing
        {
            WorkspaceDir = root,
            Path = rel,
            Exists = Directory.Exists(root),
        };
        if (!listing.Exists)
            return listing;
        if (!Directory.Exists(dir))
            throw new InvalidOperationException("目录不存在或已被删除");

        var entries = new List<AgentWorkspaceEntry>();
        try
        {
            foreach (string childDir in Directory.EnumerateDirectories(dir))
            {
                string name = System.IO.Path.GetFileName(childDir);
                if (IsInternalEntry(name))
                    continue;
                var info = new DirectoryInfo(childDir);
                entries.Add(new AgentWorkspaceEntry
                {
                    Name = name,
                    Path = JoinRelativePath(rel, name),
                    IsDirectory = true,
                    Size = 0,
                    Modified = ToUnixMs(info.LastWriteTimeUtc),
                });
            }
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                string name = System.IO.Path.GetFileName(file);
                if (IsInternalEntry(name))
                    continue;
                var info = new FileInfo(file);
                entries.Add(new AgentWorkspaceEntry
                {
                    Name = name,
                    Path = JoinRelativePath(rel, name),
                    IsDirectory = false,
                    Size = info.Length,
                    Modified = ToUnixMs(info.LastWriteTimeUtc),
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法读取目录：" + ex.Message);
        }
        entries.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory)
                return a.IsDirectory ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        listing.Entries = entries;
        return listing;
    }

    /// <summary>读取 AI 工作目录下的文本文件内容（最多 512 KB，二进制文件不返回文本）。</summary>
    public AgentWorkspaceFile ReadWorkspaceFile(string sessionId, string? relativePath)
    {
        const int maxBytes = 512 * 1024;
        string root = ResolveWorkspaceDir(sessionId);
        string rel = NormalizeRelativePath(relativePath);
        if (rel.Length == 0)
            throw new ArgumentException("缺少文件路径");
        string full = ResolveWorkspaceChild(root, rel);
        if (!Directory.Exists(root) || !File.Exists(full))
            throw new InvalidOperationException("文件不存在或已被删除");

        var info = new FileInfo(full);
        byte[] data;
        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int expected = (int)Math.Min(info.Length, maxBytes);
            data = new byte[expected];
            int read = 0;
            while (read < expected)
            {
                int n = stream.Read(data, read, expected - read);
                if (n <= 0)
                    break;
                read += n;
            }
            if (read != expected)
                Array.Resize(ref data, read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法读取文件：" + ex.Message);
        }

        bool binary = IsBinaryContent(data);
        string content;
        if (binary)
        {
            content = "";
        }
        else
        {
            content = Encoding.UTF8.GetString(data);
            if (content.Length > 0 && content[0] == '﻿')
                content = content[1..];
        }
        return new AgentWorkspaceFile
        {
            Path = rel,
            FullPath = full,
            Size = info.Length,
            Modified = ToUnixMs(info.LastWriteTimeUtc),
            Binary = binary,
            Truncated = info.Length > maxBytes,
            Content = content,
        };
    }

    /// <summary>读取 AI 工作目录下的图片文件并转为 base64（供 Markdown 内嵌图片预览，上限 4 MB）。</summary>
    public AgentWorkspaceImage ReadWorkspaceImage(string sessionId, string? relativePath)
    {
        const long maxBytes = 4 * 1024 * 1024;
        string root = ResolveWorkspaceDir(sessionId);
        string rel = NormalizeRelativePath(relativePath);
        if (rel.Length == 0)
            throw new ArgumentException("缺少文件路径");
        string? mime = ImageMime(rel);
        if (mime is null)
            throw new ArgumentException("仅支持预览常见图片格式（png、jpg、gif、webp、bmp、svg、ico）");
        string full = ResolveWorkspaceChild(root, rel);
        if (!Directory.Exists(root) || !File.Exists(full))
            throw new InvalidOperationException("图片不存在或已被删除");
        var info = new FileInfo(full);
        if (info.Length > maxBytes)
            throw new InvalidOperationException("图片过大，无法内嵌预览（上限 4 MB）");
        try
        {
            byte[] data = File.ReadAllBytes(full);
            return new AgentWorkspaceImage
            {
                Path = rel,
                Mime = mime,
                Size = data.Length,
                Base64 = Convert.ToBase64String(data),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法读取图片：" + ex.Message);
        }
    }

    private static string? ImageMime(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        _ => null,
    };

    /// <summary>校验并返回工作目录内某个文件的完整路径（供宿主用系统默认程序打开）。</summary>
    public string GetWorkspaceFilePath(string sessionId, string relativePath)
    {
        string root = ResolveWorkspaceDir(sessionId);
        string rel = NormalizeRelativePath(relativePath);
        if (rel.Length == 0)
            throw new ArgumentException("缺少文件路径");
        return ResolveWorkspaceChild(root, rel);
    }

    private static bool IsInternalEntry(string name) => name is ".termlink" or ".claude";

    private static string NormalizeRelativePath(string? relativePath)
    {
        string raw = (relativePath ?? "").Trim().Replace('\\', '/');
        var parts = new List<string>();
        foreach (string part in raw.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
                continue;
            if (part == "..")
                throw new ArgumentException("路径不能包含 ..");
            if (part.IndexOf('\0') >= 0)
                throw new ArgumentException("路径无效");
            parts.Add(part);
        }
        return string.Join('/', parts);
    }

    private static string ResolveWorkspaceChild(string root, string relativePath)
    {
        string fullRoot = System.IO.Path.GetFullPath(root);
        string full = relativePath.Length == 0
            ? fullRoot
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(fullRoot, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        string prefix = fullRoot.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
            + System.IO.Path.DirectorySeparatorChar;
        if (!full.Equals(fullRoot, StringComparison.OrdinalIgnoreCase)
            && !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("路径不在 AI 工作目录内");
        return full;
    }

    private static string JoinRelativePath(string parent, string name) =>
        string.IsNullOrEmpty(parent) ? name : parent + "/" + name;

    private static bool IsBinaryContent(byte[] data)
    {
        int limit = Math.Min(data.Length, 8000);
        for (int i = 0; i < limit; i++)
        {
            if (data[i] == 0)
                return true;
        }
        return false;
    }

    private static long ToUnixMs(DateTime utc)
    {
        DateTime value = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return new DateTimeOffset(value).ToUnixTimeMilliseconds();
    }

    private string ResolveWorkspaceDir(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)
            || !sessionId.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-'))
            throw new ArgumentException("会话 ID 无效");
        string root = Path.GetFullPath(_agentsRoot);
        string full = Path.GetFullPath(Path.Combine(root, sessionId));
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("会话 ID 无效");
        return full;
    }

    private string BuildInfo(Entry entry)
    {
        Session? session = _sessions.Get(entry.SshSessionId);
        var sb = new StringBuilder();
        sb.AppendLine($"session: {session?.Name ?? entry.SshSessionId}");
        if (session is not null)
            sb.AppendLine($"target: {session.Username}@{session.Host}:{session.Port}");
        sb.AppendLine($"workspace: {entry.WorkspaceDir}");
        return sb.ToString();
    }

    private static bool TryResolveWorkspacePath(string workspaceDir, string? input, out string resolved, out string? error)
    {
        resolved = "";
        error = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "缺少本地路径";
            return false;
        }
        string root = Path.GetFullPath(workspaceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.IsPathRooted(input) ? input : Path.Combine(root, input));
        }
        catch (Exception ex)
        {
            error = "本地路径无效：" + ex.Message;
            return false;
        }
        string prefix = root + Path.DirectorySeparatorChar;
        if (!candidate.Equals(root, StringComparison.OrdinalIgnoreCase)
            && !candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "本地路径必须位于 Agent 工作目录内";
            return false;
        }
        resolved = candidate;
        return true;
    }

    private void RaiseData(string connectionId, byte[] data)
    {
        try
        {
            DataReceived?.Invoke(new AgentDataEvent { ConnectionId = connectionId, Data = data });
        }
        catch
        {
            // 订阅方异常不影响终端读取线程
        }
    }

    private void RaiseState(string connectionId, string sessionId, string state, string? message)
    {
        try
        {
            StateChanged?.Invoke(new AgentStateEvent
            {
                ConnectionId = connectionId,
                SessionId = sessionId,
                State = state,
                Message = message,
            });
        }
        catch
        {
            // 订阅方异常不影响终端线程
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        List<Entry> entries;
        lock (_gate)
        {
            entries = _byConnection.Values.ToList();
            _byConnection.Clear();
            _tokenBySession.Clear();
            _sessionByToken.Clear();
        }
        _bridge.Dispose();
        foreach (Entry entry in entries)
        {
            try { entry.Remote.Dispose(); } catch { }
            try { entry.Pty.Dispose(); } catch { }
        }
    }
}

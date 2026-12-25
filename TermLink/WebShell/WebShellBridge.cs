using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using TermLink.Core;
using TermLink.Core.Agent;
using TermLink.Core.KnownHosts;
using TermLink.Core.Services;
using TermLink.Core.Sessions;
using TermLink.Core.Settings;
using TermLink.Core.Sftp;
using TermLink.Core.Ssh;
using TermLink.Core.Vault;

namespace TermLink.Host.WebShell;

/// <summary>
/// Vue SPA 与宿主之间的进程内 JSON-RPC（WebMessage 传输）。
/// 请求 { id, method, params } → 响应 { id, result } / { id, error }；事件 { event, payload }。
/// 只接受 termlink.local（或开发模式 dev server）来源的消息。
/// </summary>
internal sealed class WebShellBridge : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly CoreWebView2 _core;
    private readonly WebShellWindow _window;
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _uiThreadId;
    private readonly SynchronizationContext? _uiContext;
    private readonly object _promptGate = new();
    private readonly Dictionary<string, TaskCompletionSource<bool>> _hostKeyPrompts = new();
    private readonly Dictionary<string, TaskCompletionSource<string[]?>> _authPrompts = new();
    private bool _disposed;

    public WebShellBridge(CoreWebView2 core, WebShellWindow window)
    {
        _core = core;
        _window = window;
        _uiThreadId = Environment.CurrentManagedThreadId;
        _uiContext = SynchronizationContext.Current;

        CoreServices.Ssh.DataReceived += OnSshData;
        CoreServices.Ssh.StateChanged += OnSshState;
        CoreServices.Ssh.HostKeyPromptHandler = OnHostKeyPrompt;
        CoreServices.Ssh.AuthPromptHandler = OnAuthPrompt;
        CoreServices.Sftp.TransferProgress += OnSftpTransferEvent;
        CoreServices.Sftp.TransferCompleted += OnSftpTransferEvent;
        CoreServices.Agent.DataReceived += OnAgentData;
        CoreServices.Agent.StateChanged += OnAgentState;
        CoreServices.Agent.CommandRecorded += OnAgentCommand;
    }

    public Task Ready => _ready.Task;

    public bool IsReady => _ready.Task.IsCompletedSuccessfully;

    public void Attach()
    {
        _core.WebMessageReceived += OnWebMessageReceived;
    }

    public void PostEvent(string name, object? payload)
    {
        if (_disposed)
            return;
        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            PostEventCore(name, payload);
        }
        else if (_uiContext is not null)
        {
            _uiContext.Post(_ => PostEventCore(name, payload), null);
        }
        else
        {
            _window.Dispatcher.BeginInvoke(new Action(() => PostEventCore(name, payload)), DispatcherPriority.Normal);
        }
    }

    private void PostEventCore(string name, object? payload)
    {
        if (_disposed)
            return;
        try
        {
            string json = JsonSerializer.Serialize(new { @event = name, payload }, JsonOptions);
            _core.PostWebMessageAsJson(json);
        }
        catch
        {
            // 页面销毁/进程退出时忽略
        }
    }

    private void OnSshData(SshDataEvent e)
    {
        PostEvent("ssh.data", new
        {
            connectionId = e.ConnectionId,
            data = Convert.ToBase64String(e.Data),
        });
    }

    private void OnSshState(SshStateEvent e)
    {
        PostEvent("ssh.state", new
        {
            connectionId = e.ConnectionId,
            sessionId = e.SessionId,
            state = e.State,
            message = e.Message,
        });
    }

    private void OnAgentData(AgentDataEvent e)
    {
        // Agent 本地终端（Claude Code）复用 ssh.data 通道，前端终端组件无需区分来源
        PostEvent("ssh.data", new
        {
            connectionId = e.ConnectionId,
            data = Convert.ToBase64String(e.Data),
        });
    }

    private void OnAgentState(AgentStateEvent e)
    {
        if (e.State is "disconnected" or "failed")
            CoreServices.Sftp.CloseConnection(e.ConnectionId);
        PostEvent("ssh.state", new
        {
            connectionId = e.ConnectionId,
            sessionId = e.SessionId,
            state = e.State,
            message = e.Message,
        });
    }

    private void OnAgentCommand(AgentCommandRecord record)
    {
        PostEvent("agent.command", record);
    }

    private void OnSftpTransferEvent(SftpTransferInfo transfer)
    {
        string eventName = transfer.State is "done" or "failed" or "canceled" ? "sftp.transferDone" : "sftp.progress";
        PostEvent(eventName, new
        {
            transferId = transfer.TransferId,
            connectionId = transfer.ConnectionId,
            direction = transfer.Direction,
            fileName = transfer.FileName,
            localPath = transfer.LocalPath,
            remotePath = transfer.RemotePath,
            state = transfer.State,
            transferredBytes = transfer.TransferredBytes,
            totalBytes = transfer.TotalBytes,
            error = transfer.Error,
            createdAt = transfer.CreatedAt,
        });
    }

    private Task<bool> OnHostKeyPrompt(HostKeyPromptRequest request)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string promptId = IdGen.New("hk");
        lock (_promptGate)
            _hostKeyPrompts[promptId] = tcs;
        PostEvent("ssh.hostKeyPrompt", new
        {
            promptId,
            connectionId = request.ConnectionId,
            host = request.Host,
            port = request.Port,
            keyType = request.KeyType,
            fingerprint = request.Fingerprint,
            verdict = request.Verdict,
            existingFingerprint = request.ExistingFingerprint,
        });
        return tcs.Task;
    }

    private Task<string[]?> OnAuthPrompt(AuthPromptRequest request)
    {
        var tcs = new TaskCompletionSource<string[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string promptId = IdGen.New("auth");
        lock (_promptGate)
            _authPrompts[promptId] = tcs;
        PostEvent("ssh.authPrompt", new
        {
            promptId,
            connectionId = request.ConnectionId,
            instruction = request.Instruction,
            prompts = request.Prompts.Select(item => new { prompt = item.Prompt, echo = item.Echo }).ToArray(),
        });
        return tcs.Task;
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        long id = 0;
        try
        {
            if (!_window.IsTrustedOrigin(e.Source))
            {
                Log($"拒绝来源不明的 WebMessage：{e.Source}");
                return;
            }

            using JsonDocument document = JsonDocument.Parse(e.WebMessageAsJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                using JsonDocument inner = JsonDocument.Parse(root.GetString() ?? "{}");
                root = inner.RootElement.Clone();
            }
            if (root.ValueKind != JsonValueKind.Object)
                return;
            if (!root.TryGetProperty("id", out JsonElement idElement) || !idElement.TryGetInt64(out id))
                return;
            if (!root.TryGetProperty("method", out JsonElement methodElement) || methodElement.ValueKind != JsonValueKind.String)
                return;

            string method = methodElement.GetString() ?? "";
            JsonElement? parameters = root.TryGetProperty("params", out JsonElement parametersElement)
                ? parametersElement.Clone()
                : null;

            object? result = await DispatchAsync(method, parameters).ConfigureAwait(true);
            PostResult(id, result);
        }
        catch (RpcException ex)
        {
            PostError(id, ex.Code, ex.Message);
        }
        catch (VaultLockedException ex)
        {
            PostError(id, "VAULT_LOCKED", ex.Message);
        }
        catch (VaultPasswordException ex)
        {
            PostError(id, "VAULT_BAD_PASSWORD", ex.Message);
        }
        catch (Exception ex)
        {
            Log($"RPC 失败: {ex}");
            if (id != 0)
                PostError(id, "E_HOST", ex.Message);
        }
    }

    private async Task<object?> DispatchAsync(string method, JsonElement? p)
    {
        switch (method)
        {
            case "app.ready":
                _ready.TrySetResult(true);
                return new { ok = true };

            case "app.info":
                return new
                {
                    name = "燧岚终端",
                    version = typeof(WebShellBridge).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
                    dataDir = AppPaths.UserDataDirectory,
                    devMode = WebShellWindow.IsDevMode,
                    platform = "windows",
                };

            case "log.error":
            {
                string message = Str(p, "message") ?? "";
                string source = Str(p, "source") ?? "webui";
                string stack = Str(p, "stack") ?? "";
                try
                {
                    Directory.CreateDirectory(AppPaths.LogDirectory);
                    File.AppendAllText(
                        Path.Combine(AppPaths.LogDirectory, "webui.log"),
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {message}\n{stack}\n\n");
                }
                catch
                {
                    // 写日志失败忽略
                }
                return new { ok = true };
            }

            case "window.minimize":
                _window.MinimizeWindow();
                return new { ok = true };

            case "window.maximize":
                return new { maximized = _window.ToggleMaximize() };

            case "window.close":
            {
                bool force = Bool(p, "force") ?? false;
                _ = _window.Dispatcher.BeginInvoke(new Action(() => _window.CloseWindow(force)), DispatcherPriority.Background);
                return new { ok = true };
            }

            case "window.drag":
                _ = _window.Dispatcher.BeginInvoke(new Action(() => _window.BeginWindowDrag()), DispatcherPriority.Background);
                return new { ok = true };

            case "window.resize":
            {
                string edge = Str(p, "edge") ?? "";
                _ = _window.Dispatcher.BeginInvoke(new Action(() => _window.BeginWindowResize(edge)), DispatcherPriority.Background);
                return new { ok = true };
            }

            case "settings.get":
                return new { settings = CoreServices.Settings.Get() };

            case "settings.set":
            {
                AppSettings settings = Deserialize<AppSettings>(p, "settings")
                    ?? throw new RpcException("E_PARAM", "缺少 settings");
                return new { settings = CoreServices.Settings.Update(settings) };
            }

            case "settings.reset":
                return new { settings = CoreServices.Settings.Reset() };

            case "session.tree":
            {
                SessionsDocument doc = CoreServices.Sessions.Snapshot();
                return new { groups = doc.Groups, sessions = doc.Sessions };
            }

            case "session.save":
            {
                Session session = Deserialize<Session>(p, "session")
                    ?? throw new RpcException("E_PARAM", "缺少 session");
                SessionSecrets? secrets = Deserialize<SessionSecrets>(p, "secrets");
                ApplySecrets(session, secrets);
                return new { session = CoreServices.Sessions.Save(session) };
            }

            case "session.delete":
            {
                string id = Str(p, "id") ?? throw new RpcException("E_PARAM", "缺少 id");
                Session? existing = CoreServices.Sessions.Get(id);
                bool removed = CoreServices.Sessions.Delete(id);
                if (removed && existing is not null)
                {
                    CoreServices.Monitor.Close(id);
                    CleanupUnusedSecrets(existing);
                }
                return new { ok = removed };
            }

            case "session.duplicate":
            {
                string id = Str(p, "id") ?? throw new RpcException("E_PARAM", "缺少 id");
                Session copy = CoreServices.Sessions.Duplicate(id) ?? throw new RpcException("E_NOT_FOUND", "会话不存在");
                return new { session = copy };
            }

            case "session.move":
            {
                string id = Str(p, "id") ?? throw new RpcException("E_PARAM", "缺少 id");
                string? groupId = Str(p, "groupId");
                int index = Int(p, "index") ?? -1;
                return new { ok = CoreServices.Sessions.MoveSession(id, groupId, index) };
            }

            case "group.save":
            {
                SessionGroup group = Deserialize<SessionGroup>(p, "group")
                    ?? throw new RpcException("E_PARAM", "缺少 group");
                return new { group = CoreServices.Sessions.SaveGroup(group) };
            }

            case "group.delete":
            {
                string id = Str(p, "id") ?? throw new RpcException("E_PARAM", "缺少 id");
                return new { ok = CoreServices.Sessions.DeleteGroup(id) };
            }

            case "session.importSshConfig":
            {
                string? content = Str(p, "content");
                if (content is null)
                {
                    string path = Str(p, "path")
                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");
                    if (!File.Exists(path))
                        throw new RpcException("E_NOT_FOUND", $"找不到 SSH 配置文件：{path}");
                    content = File.ReadAllText(path);
                }
                return CoreServices.Sessions.ImportSshConfig(content);
            }

            case "agent.open":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                Session session = CoreServices.Sessions.Get(sessionId)
                    ?? throw new RpcException("E_NOT_FOUND", "会话不存在");
                AgentSettings agentSettings = CoreServices.Settings.Get().Agent ?? new AgentSettings();
                int cols = Int(p, "cols") ?? 120;
                int rows = Int(p, "rows") ?? 36;
                try
                {
                    AgentOpenResult result = CoreServices.Agent.Open(
                        session, agentSettings.ClaudePath, agentSettings.ExtraArgs, cols, rows);
                    return new
                    {
                        connectionId = result.ConnectionId,
                        workspaceDir = result.WorkspaceDir,
                        title = result.Title,
                    };
                }
                catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
                {
                    throw new RpcException("E_AGENT", ex.Message);
                }
            }

            case "agent.history":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                int limit = Int(p, "limit") ?? 200;
                try
                {
                    return new { records = CoreServices.Agent.GetHistory(sessionId, limit) };
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
            }

            case "agent.clearHistory":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                try
                {
                    return new { ok = CoreServices.Agent.ClearHistory(sessionId) };
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
            }

            case "agent.workspaceList":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                string? path = Str(p, "path");
                try
                {
                    return await Task.Run(() => CoreServices.Agent.ListWorkspace(sessionId, path)).ConfigureAwait(true);
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
                catch (InvalidOperationException ex)
                {
                    throw new RpcException("E_NOT_FOUND", ex.Message);
                }
            }

            case "agent.workspaceRead":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                string? path = Str(p, "path");
                try
                {
                    return await Task.Run(() => CoreServices.Agent.ReadWorkspaceFile(sessionId, path)).ConfigureAwait(true);
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
                catch (InvalidOperationException ex)
                {
                    throw new RpcException("E_NOT_FOUND", ex.Message);
                }
            }

            case "agent.workspaceImage":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                string? path = Str(p, "path");
                try
                {
                    return await Task.Run(() => CoreServices.Agent.ReadWorkspaceImage(sessionId, path)).ConfigureAwait(true);
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
                catch (InvalidOperationException ex)
                {
                    throw new RpcException("E_NOT_FOUND", ex.Message);
                }
            }

            case "agent.revealWorkspace":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                string dir;
                try
                {
                    dir = CoreServices.Agent.GetWorkspaceDirectory(sessionId);
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
                if (!Directory.Exists(dir))
                    throw new RpcException("E_NOT_FOUND", "AI 工作目录尚未创建");
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = false });
                }
                catch
                {
                    throw new RpcException("E_HOST", "无法打开资源管理器");
                }
                return new { ok = true };
            }

            case "agent.openWorkspaceFile":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                string path = Str(p, "path") ?? throw new RpcException("E_PARAM", "缺少 path");
                string full;
                try
                {
                    full = CoreServices.Agent.GetWorkspaceFilePath(sessionId, path);
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
                if (!File.Exists(full))
                    throw new RpcException("E_NOT_FOUND", "文件不存在或已被删除");
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true });
                }
                catch
                {
                    throw new RpcException("E_HOST", "无法用系统默认程序打开该文件");
                }
                return new { ok = true };
            }

            case "monitor.collect":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                try
                {
                    return await CoreServices.Monitor.CollectAsync(sessionId).ConfigureAwait(true);
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                    throw new RpcException("E_MONITOR", ex.Message);
                }
            }

            case "ssh.connect":
            {
                string sessionId = Str(p, "sessionId") ?? throw new RpcException("E_PARAM", "缺少 sessionId");
                Session session = CoreServices.Sessions.Get(sessionId)
                    ?? throw new RpcException("E_NOT_FOUND", "会话不存在");
                SshConnectRequest request = SshRequestFactory.Build(session, CoreServices.Sessions, CoreServices.Vault);
                int? cols = Int(p, "cols");
                int? rows = Int(p, "rows");
                if (cols is > 0) request.Cols = cols.Value;
                if (rows is > 0) request.Rows = rows.Value;
                string connectionId = CoreServices.Ssh.Connect(request);
                return new { connectionId };
            }

            case "ssh.write":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                string? text = Str(p, "text");
                if (text is not null)
                {
                    string? encoding = Str(p, "encoding");
                    bool ok = CoreServices.Ssh.WriteText(connectionId, text, encoding)
                        || CoreServices.Agent.WriteText(connectionId, text, encoding);
                    return new { ok };
                }
                string data = Str(p, "data") ?? "";
                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(data);
                }
                catch (FormatException)
                {
                    throw new RpcException("E_PARAM", "data 不是合法 base64");
                }
                bool written = CoreServices.Ssh.Write(connectionId, bytes)
                    || CoreServices.Agent.Write(connectionId, bytes);
                return new { ok = written };
            }

            case "ssh.resize":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                int cols = Int(p, "cols") ?? 0;
                int rows = Int(p, "rows") ?? 0;
                bool ok = CoreServices.Ssh.Resize(connectionId, cols, rows)
                    || CoreServices.Agent.Resize(connectionId, cols, rows);
                return new { ok };
            }

            case "ssh.ack":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                long bytes = Long(p, "bytes") ?? 0;
                bool ok = CoreServices.Ssh.Acknowledge(connectionId, bytes)
                    || CoreServices.Agent.Acknowledge(connectionId, bytes);
                return new { ok };
            }

            case "ssh.disconnect":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                CoreServices.Sftp.CloseConnection(connectionId);
                bool ok = CoreServices.Ssh.Disconnect(connectionId)
                    || CoreServices.Agent.Disconnect(connectionId);
                return new { ok };
            }

            case "ssh.hostKeyDecision":
            {
                string promptId = Str(p, "promptId") ?? "";
                bool accept = Bool(p, "accept") ?? false;
                TaskCompletionSource<bool>? tcs;
                lock (_promptGate)
                    _hostKeyPrompts.Remove(promptId, out tcs);
                tcs?.TrySetResult(accept);
                return new { ok = true };
            }

            case "ssh.authRespond":
            {
                string promptId = Str(p, "promptId") ?? "";
                string[]? responses = ReadStringArray(p, "responses");
                TaskCompletionSource<string[]?>? tcs;
                lock (_promptGate)
                    _authPrompts.Remove(promptId, out tcs);
                tcs?.TrySetResult(responses);
                return new { ok = true };
            }

            case "vault.status":
                return CoreServices.Vault.Status();

            case "vault.unlock":
            {
                string? password = Str(p, "password");
                CoreServices.Vault.Unlock(password);
                return CoreServices.Vault.Status();
            }

            case "vault.lock":
                CoreServices.Vault.Lock();
                return CoreServices.Vault.Status();

            case "vault.setMasterPassword":
            {
                string password = Str(p, "password") ?? "";
                try
                {
                    CoreServices.Vault.SetMasterPassword(password);
                }
                catch (ArgumentException ex)
                {
                    throw new RpcException("E_PARAM", ex.Message);
                }
                return CoreServices.Vault.Status();
            }

            case "vault.removeMasterPassword":
                CoreServices.Vault.RemoveMasterPassword();
                return CoreServices.Vault.Status();

            case "knownHosts.list":
                return new { hosts = CoreServices.KnownHosts.List() };

            case "knownHosts.remove":
            {
                string host = Str(p, "host") ?? throw new RpcException("E_PARAM", "缺少 host");
                int port = Int(p, "port") ?? 22;
                string? keyType = Str(p, "keyType");
                return new { ok = CoreServices.KnownHosts.Remove(host, port, keyType) };
            }

            case "knownHosts.import":
            {
                string content = Str(p, "content") ?? "";
                return new { count = CoreServices.KnownHosts.ImportOpenSsh(content) };
            }

            case "app.pickFile":
            {
                var dialog = new OpenFileDialog
                {
                    Title = Str(p, "title") ?? "选择文件",
                    Filter = Str(p, "filter") ?? "所有文件|*.*",
                    CheckFileExists = true,
                };
                bool? ok = dialog.ShowDialog(_window);
                return new { path = ok == true ? dialog.FileName : null };
            }

            case "app.pickFiles":
            {
                var dialog = new OpenFileDialog
                {
                    Title = Str(p, "title") ?? "选择文件",
                    Filter = Str(p, "filter") ?? "所有文件|*.*",
                    CheckFileExists = true,
                    Multiselect = true,
                };
                bool? ok = dialog.ShowDialog(_window);
                return new { paths = ok == true ? dialog.FileNames : Array.Empty<string>() };
            }

            case "app.pickSaveFile":
            {
                var dialog = new SaveFileDialog
                {
                    Title = Str(p, "title") ?? "保存文件",
                    FileName = Str(p, "defaultName") ?? "",
                    Filter = Str(p, "filter") ?? "所有文件|*.*",
                    OverwritePrompt = true,
                    CheckPathExists = true,
                };
                bool? ok = dialog.ShowDialog(_window);
                return new { path = ok == true ? dialog.FileName : null };
            }

            case "sftp.open":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                string homePath = await Task.Run(() => CoreServices.Sftp.Open(connectionId)).ConfigureAwait(true);
                return new { homePath };
            }

            case "sftp.close":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                CoreServices.Sftp.CloseConnection(connectionId);
                return new { ok = true };
            }

            case "sftp.list":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                string path = Str(p, "path") ?? "";
                return await Task.Run(() => CoreServices.Sftp.List(connectionId, path)).ConfigureAwait(true);
            }

            case "sftp.mkdir":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                string path = Str(p, "path") ?? throw new RpcException("E_PARAM", "缺少 path");
                await Task.Run(() => CoreServices.Sftp.Mkdir(connectionId, path)).ConfigureAwait(true);
                return new { ok = true };
            }

            case "sftp.rename":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                string path = Str(p, "path") ?? throw new RpcException("E_PARAM", "缺少 path");
                string newPath = Str(p, "newPath") ?? throw new RpcException("E_PARAM", "缺少 newPath");
                await Task.Run(() => CoreServices.Sftp.Rename(connectionId, path, newPath)).ConfigureAwait(true);
                return new { ok = true };
            }

            case "sftp.remove":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                string[] paths = ReadStringArray(p, "paths") ?? throw new RpcException("E_PARAM", "缺少 paths");
                bool recursive = Bool(p, "recursive") ?? false;
                return await Task.Run(() => CoreServices.Sftp.Remove(connectionId, paths, recursive)).ConfigureAwait(true);
            }

            case "sftp.upload":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                string localPath = Str(p, "localPath") ?? throw new RpcException("E_PARAM", "缺少 localPath");
                string remotePath = Str(p, "remotePath") ?? throw new RpcException("E_PARAM", "缺少 remotePath");
                bool overwrite = Bool(p, "overwrite") ?? false;
                string transferId = await Task.Run(
                    () => CoreServices.Sftp.StartUpload(connectionId, localPath, remotePath, overwrite)).ConfigureAwait(true);
                return new { transferId };
            }

            case "sftp.download":
            {
                string connectionId = Str(p, "connectionId") ?? throw new RpcException("E_PARAM", "缺少 connectionId");
                string remotePath = Str(p, "remotePath") ?? throw new RpcException("E_PARAM", "缺少 remotePath");
                string localPath = Str(p, "localPath") ?? throw new RpcException("E_PARAM", "缺少 localPath");
                string transferId = await Task.Run(
                    () => CoreServices.Sftp.StartDownload(connectionId, remotePath, localPath)).ConfigureAwait(true);
                return new { transferId };
            }

            case "sftp.cancelTransfer":
            {
                string transferId = Str(p, "transferId") ?? throw new RpcException("E_PARAM", "缺少 transferId");
                return new { ok = CoreServices.Sftp.CancelTransfer(transferId) };
            }

            case "sftp.transfers":
                return new { transfers = CoreServices.Sftp.ListTransfers(Str(p, "connectionId")) };

            case "app.openExternal":
            {
                string url = Str(p, "url") ?? "";
                if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                    && uri.Scheme is "http" or "https" or "mailto")
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                    }
                    catch
                    {
                        // 打开失败忽略
                    }
                }
                return new { ok = true };
            }

            default:
                throw new RpcException("E_METHOD", $"未知方法：{method}");
        }
    }

    private static void ApplySecrets(Session session, SessionSecrets? secrets)
    {
        if (secrets is null)
            return;
        session.Auth ??= new AuthConfig();
        session.Proxy ??= new ProxyConfig();

        if (secrets.Password is not null)
            session.Auth.PasswordRef = StoreSecret(session.Auth.PasswordRef, "password", secrets.Password, $"{session.Name} 登录密码");
        if (secrets.Passphrase is not null)
            session.Auth.PassphraseRef = StoreSecret(session.Auth.PassphraseRef, "passphrase", secrets.Passphrase, $"{session.Name} 私钥口令");
        if (secrets.ProxyPassword is not null)
            session.Proxy.PasswordRef = StoreSecret(session.Proxy.PasswordRef, "proxyPassword", secrets.ProxyPassword, $"{session.Name} 代理密码");
        if (secrets.PrivateKeyContent is not null)
        {
            if (string.IsNullOrWhiteSpace(secrets.PrivateKeyContent))
            {
                if (!string.IsNullOrWhiteSpace(session.Auth.KeyId))
                    CoreServices.Vault.DeleteSecret(session.Auth.KeyId);
                session.Auth.KeyId = null;
            }
            else
            {
                string id = string.IsNullOrWhiteSpace(session.Auth.KeyId) ? IdGen.New("key") : session.Auth.KeyId;
                CoreServices.Vault.SetSecret(id, "privateKey", secrets.PrivateKeyContent, $"{session.Name} 私钥");
                session.Auth.KeyId = id;
            }
        }
    }

    private static string? StoreSecret(string? existingRef, string kind, string value, string label)
    {
        string? id = SecretRef.TryGetId(existingRef);
        if (string.IsNullOrEmpty(value))
        {
            if (id is not null)
                CoreServices.Vault.DeleteSecret(id);
            return null;
        }
        id ??= IdGen.New("cred");
        CoreServices.Vault.SetSecret(id, kind, value, label);
        return SecretRef.Create(id);
    }

    private static void CleanupUnusedSecrets(Session deleted)
    {
        var stillUsed = new HashSet<string>(StringComparer.Ordinal);
        foreach (Session s in CoreServices.Sessions.Snapshot().Sessions)
        {
            AddRef(stillUsed, s.Auth?.PasswordRef);
            AddRef(stillUsed, s.Auth?.PassphraseRef);
            AddRef(stillUsed, s.Auth?.KeyId);
            AddRef(stillUsed, s.Proxy?.PasswordRef);
        }

        var candidates = new HashSet<string>(StringComparer.Ordinal);
        AddRef(candidates, deleted.Auth?.PasswordRef);
        AddRef(candidates, deleted.Auth?.PassphraseRef);
        AddRef(candidates, deleted.Auth?.KeyId);
        AddRef(candidates, deleted.Proxy?.PasswordRef);
        candidates.ExceptWith(stillUsed);

        foreach (string id in candidates)
        {
            try { CoreServices.Vault.DeleteSecret(id); } catch { }
        }

        static void AddRef(HashSet<string> set, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            string id = SecretRef.TryGetId(value) ?? value;
            if (!string.IsNullOrWhiteSpace(id))
                set.Add(id);
        }
    }

    private static string? Str(JsonElement? p, string name)
    {
        if (p is { ValueKind: JsonValueKind.Object } e
            && e.TryGetProperty(name, out JsonElement v)
            && v.ValueKind == JsonValueKind.String)
            return v.GetString();
        return null;
    }

    private static int? Int(JsonElement? p, string name)
    {
        if (p is { ValueKind: JsonValueKind.Object } e
            && e.TryGetProperty(name, out JsonElement v)
            && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt32(out int n))
            return n;
        return null;
    }

    private static long? Long(JsonElement? p, string name)
    {
        if (p is { ValueKind: JsonValueKind.Object } e
            && e.TryGetProperty(name, out JsonElement v)
            && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt64(out long n))
            return n;
        return null;
    }

    private static bool? Bool(JsonElement? p, string name)
    {
        if (p is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out JsonElement v))
        {
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.False) return false;
        }
        return null;
    }

    private static T? Deserialize<T>(JsonElement? p, string name) where T : class
    {
        if (p is not { ValueKind: JsonValueKind.Object } e || !e.TryGetProperty(name, out JsonElement v))
            return null;
        if (v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        return JsonSerializer.Deserialize<T>(v.GetRawText(), JsonFile.Options);
    }

    private static string[]? ReadStringArray(JsonElement? p, string name)
    {
        if (p is not { ValueKind: JsonValueKind.Object } e || !e.TryGetProperty(name, out JsonElement v))
            return null;
        if (v.ValueKind == JsonValueKind.Null)
            return null;
        if (v.ValueKind != JsonValueKind.Array)
            return null;
        return v.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "").ToArray();
    }

    private void PostResult(long id, object? result)
    {
        if (_disposed)
            return;
        try
        {
            string json = JsonSerializer.Serialize(new { id, result }, JsonOptions);
            _core.PostWebMessageAsJson(json);
        }
        catch
        {
            // 页面销毁时忽略
        }
    }

    private void PostError(long id, string code, string message)
    {
        if (_disposed)
            return;
        try
        {
            string json = JsonSerializer.Serialize(new { id, error = new { code, message } }, JsonOptions);
            _core.PostWebMessageAsJson(json);
        }
        catch
        {
            // 页面销毁时忽略
        }
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            File.AppendAllText(
                Path.Combine(AppPaths.LogDirectory, "bridge.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\n");
        }
        catch
        {
            // 写日志失败忽略
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _core.WebMessageReceived -= OnWebMessageReceived;
        CoreServices.Ssh.DataReceived -= OnSshData;
        CoreServices.Ssh.StateChanged -= OnSshState;
        CoreServices.Ssh.HostKeyPromptHandler = null;
        CoreServices.Ssh.AuthPromptHandler = null;
        CoreServices.Sftp.TransferProgress -= OnSftpTransferEvent;
        CoreServices.Sftp.TransferCompleted -= OnSftpTransferEvent;
        CoreServices.Agent.DataReceived -= OnAgentData;
        CoreServices.Agent.StateChanged -= OnAgentState;
        CoreServices.Agent.CommandRecorded -= OnAgentCommand;
        lock (_promptGate)
        {
            foreach (TaskCompletionSource<bool> tcs in _hostKeyPrompts.Values)
                tcs.TrySetResult(false);
            _hostKeyPrompts.Clear();
            foreach (TaskCompletionSource<string[]?> tcs in _authPrompts.Values)
                tcs.TrySetResult(null);
            _authPrompts.Clear();
        }
    }

    private sealed class RpcException : Exception
    {
        public RpcException(string code, string message) : base(message)
        {
            Code = code;
        }

        public string Code { get; }
    }
}

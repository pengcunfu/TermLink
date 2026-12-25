using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TermLink.Core;
using TermLink.Core.Agent;
using TermLink.Core.KnownHosts;
using TermLink.Core.Sessions;
using TermLink.Core.Ssh;
using TermLink.Core.Vault;

namespace TermLink.Tests;

public class AgentTests
{
    [Fact]
    public void Workspace_PrepareWritesFilesAndPreservesUserContent()
    {
        using var dir = new TempDir();
        var sessions = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        Session jump = sessions.Save(new Session { Name = "jump-01", Host = "10.0.0.2", Username = "ops", Port = 2222 });
        Session target = sessions.Save(new Session
        {
            Name = "prod-web-01",
            Host = "10.0.0.10",
            Username = "deploy",
            Port = 22,
            JumpHosts = new List<string> { jump.Id },
            Notes = "nginx 前端节点",
        });
        string workspace = Path.Combine(dir.Path, "agents", target.Id);

        AgentWorkspace.Prepare(workspace, target, sessions, "pipe-a", "token-a");

        string claudeMd = File.ReadAllText(Path.Combine(workspace, "CLAUDE.md"));
        Assert.Contains("prod-web-01", claudeMd);
        Assert.Contains("deploy@10.0.0.10:22", claudeMd);
        Assert.Contains("jump-01", claudeMd);
        Assert.Contains("nginx 前端节点", claudeMd);
        Assert.Contains(AgentWorkspace.HelperCommand, claudeMd);
        Assert.Contains(AgentWorkspace.ManagedBegin, claudeMd);
        Assert.Contains(AgentWorkspace.ManagedEnd, claudeMd);

        Assert.True(File.Exists(Path.Combine(workspace, ".termlink", "bin", "termlink-remote.cmd")));
        string ps1 = File.ReadAllText(Path.Combine(workspace, ".termlink", "bin", "termlink-remote.ps1"));
        Assert.Contains("NamedPipeClientStream", ps1);
        Assert.Contains("--timeout", ps1);
        Assert.True(File.Exists(Path.Combine(workspace, ".claude", "settings.json")));

        AgentConnectionConfig? config = JsonFile.Read<AgentConnectionConfig>(Path.Combine(workspace, ".termlink", "config.json"));
        Assert.NotNull(config);
        Assert.Equal("pipe-a", config!.PipeName);
        Assert.Equal("token-a", config.Token);
        Assert.Equal(target.Id, config.SessionId);
        Assert.Equal("deploy", config.Username);

        // 用户自己在 CLAUDE.md 里追加的内容必须保留，受管区块随会话信息更新
        File.AppendAllText(Path.Combine(workspace, "CLAUDE.md"), "\n## 我的笔记\n\n不要动 /etc/nginx/conf.d/prod.conf\n");
        Session updated = sessions.Get(target.Id)!;
        updated.Notes = "新备注";
        AgentWorkspace.Prepare(workspace, updated, sessions, "pipe-b", "token-b");

        string updatedMd = File.ReadAllText(Path.Combine(workspace, "CLAUDE.md"));
        Assert.Contains("不要动 /etc/nginx/conf.d/prod.conf", updatedMd);
        Assert.Contains("新备注", updatedMd);
        Assert.DoesNotContain("nginx 前端节点", updatedMd);
        Assert.Equal(1, CountOccurrences(updatedMd, AgentWorkspace.ManagedBegin));
        Assert.Equal(1, CountOccurrences(updatedMd, AgentWorkspace.ManagedEnd));

        config = JsonFile.Read<AgentConnectionConfig>(Path.Combine(workspace, ".termlink", "config.json"));
        Assert.Equal("pipe-b", config!.PipeName);
        Assert.Equal("token-b", config.Token);
    }

    [Fact]
    public void Workspace_UpsertManagedBlockAppendsWhenMissing()
    {
        using var dir = new TempDir();
        string path = dir.File("CLAUDE.md");
        File.WriteAllText(path, "# 已有内容\n\n保留我\n");

        AgentWorkspace.UpsertManagedBlock(path, AgentWorkspace.ManagedBegin + "\n managed \n" + AgentWorkspace.ManagedEnd);

        string text = File.ReadAllText(path);
        Assert.Contains("保留我", text);
        Assert.Contains(" managed ", text);
        Assert.Equal(1, CountOccurrences(text, AgentWorkspace.ManagedBegin));
    }

    [Fact]
    public void ClaudeCli_FindsAndBuildsCommands()
    {
        using var dir = new TempDir();
        string cmdPath = dir.File("claude.cmd");
        File.WriteAllText(cmdPath, "@echo off\r\n");

        string? found = ClaudeCli.Find(null, pathEnv: dir.Path, extraDirectories: Array.Empty<string>());
        Assert.Equal(Path.GetFullPath(cmdPath), found);

        ClaudeCommand cmd = ClaudeCli.Resolve(null, "--model sonnet", pathEnv: dir.Path, extraDirectories: Array.Empty<string>());
        Assert.EndsWith("cmd.exe", cmd.Executable, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/d /s /c", cmd.Arguments);
        Assert.Contains("\"" + Path.GetFullPath(cmdPath) + "\"", cmd.Arguments);
        Assert.Contains("--model sonnet", cmd.Arguments);

        string exePath = dir.File("claude.exe");
        File.WriteAllText(exePath, "");
        ClaudeCommand exe = ClaudeCli.Build(exePath, "--version");
        Assert.Equal(exePath, exe.Executable);
        Assert.Equal("--version", exe.Arguments);
        Assert.Equal("\"" + exePath + "\" --version", ClaudeCli.ComposeCommandLine(exe));

        Assert.Null(ClaudeCli.Find(dir.File("missing-claude.exe"), pathEnv: dir.Path, extraDirectories: Array.Empty<string>()));
    }

    [Fact]
    public async Task BridgeServer_FramesRequestAndResponse()
    {
        if (!OperatingSystem.IsWindows())
            return;

        string pipeName = "termlink-test-" + Guid.NewGuid().ToString("N")[..10];
        AgentPipeRequest? seen = null;
        using var server = new AgentBridgeServer(pipeName, request =>
        {
            seen = request;
            return Task.FromResult(AgentPipeResponse.Success(7, "你好\r\n", "warn"));
        });
        server.Start();

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000);
        byte[] requestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            token = "tok",
            action = "exec",
            command = "echo hi",
            timeoutSec = 30,
        });
        await AgentBridgeServer.WriteFrameAsync(client, requestBytes, CancellationToken.None);
        byte[]? responseBytes = await AgentBridgeServer.ReadFrameAsync(client, 1024 * 1024, CancellationToken.None);
        Assert.NotNull(responseBytes);
        AgentPipeResponse? response = JsonSerializer.Deserialize<AgentPipeResponse>(responseBytes!, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        });
        Assert.NotNull(seen);
        Assert.Equal("tok", seen!.Token);
        Assert.Equal("exec", seen.Action);
        Assert.Equal("echo hi", seen.Command);
        Assert.Equal(30, seen.TimeoutSec);
        Assert.NotNull(response);
        Assert.True(response!.Ok);
        Assert.Equal(7, response.ExitCode);
        Assert.Equal("你好\r\n", response.Stdout);
        Assert.Equal("warn", response.Stderr);
    }

    [Fact]
    public async Task ConPtySession_RunsCommandAndStreamsOutput()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var dir = new TempDir();
        string cmd = Environment.GetEnvironmentVariable("ComSpec") ?? @"C:\Windows\System32\cmd.exe";
        var output = new StringBuilder();
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = ConPtySession.Start(
            "test",
            $"\"{cmd}\" /d /c \"echo termlink-pty-ok\"",
            dir.Path,
            80,
            25,
            new Dictionary<string, string?> { ["TERM"] = "xterm-256color" },
            data =>
            {
                lock (output)
                    output.Append(Encoding.UTF8.GetString(data));
            },
            code => exited.TrySetResult(code));

        Task completed = await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(completed == exited.Task, "进程未在 10 秒内退出");
        await Task.Delay(300);
        string text;
        lock (output)
            text = output.ToString();
        Assert.Contains("termlink-pty-ok", text);
    }

    [Fact]
    public async Task AgentOpen_CreatesWorkspaceAndLaunchesClaudeCommand()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var dir = new TempDir();
        var sessions = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        var vault = new VaultService(dir.File("vault.dat"));
        var knownHosts = new KnownHostsStore(dir.File("known_hosts.json"));
        using var ssh = new SshConnectionManager(knownHosts);
        Session session = sessions.Save(new Session { Name = "demo-server", Host = "10.0.0.9", Username = "ops" });

        string fakeClaude = dir.File("claude.cmd");
        File.WriteAllText(fakeClaude,
            "@echo off\r\n" +
            "echo fake-claude-started %*\r\n" +
            "ping -n 2 127.0.0.1 >nul\r\n" +
            "call termlink-remote.cmd info\r\n" +
            "echo helper-exit=%ERRORLEVEL%\r\n" +
            "ping -n 2 127.0.0.1 >nul\r\n" +
            "exit /b 0\r\n");

        using var manager = new AgentTerminalManager(ssh, sessions, vault, agentsRoot: dir.File("agents"));
        var output = new StringBuilder();
        var states = new List<AgentStateEvent>();
        var outputSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource<AgentStateEvent>(TaskCreationOptions.RunContinuationsAsynchronously);

        manager.DataReceived += e =>
        {
            lock (output)
            {
                output.Append(Encoding.UTF8.GetString(e.Data));
                if (output.ToString().Contains("fake-claude-started", StringComparison.Ordinal))
                    outputSeen.TrySetResult(true);
            }
        };
        manager.StateChanged += e =>
        {
            lock (states)
                states.Add(e);
            if (e.State == "disconnected")
                disconnected.TrySetResult(e);
        };

        AgentOpenResult result = manager.Open(session, fakeClaude, "--demo arg", 100, 30);
        Assert.NotEmpty(result.ConnectionId);
        Assert.StartsWith("AI · demo-server", result.Title);
        Assert.True(File.Exists(Path.Combine(result.WorkspaceDir, "CLAUDE.md")));
        Assert.Equal(1, manager.ActiveCount);

        Task seen = await Task.WhenAny(outputSeen.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(seen == outputSeen.Task, "未在终端输出中看到 Claude 启动信息");

        Task done = await Task.WhenAny(disconnected.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.True(done == disconnected.Task, "Agent 进程退出后未收到 disconnected 状态");
        string message;
        lock (states)
            message = states.Last().Message ?? "";
        Assert.Contains("Claude Code 已退出", message);
        Assert.Equal(0, manager.ActiveCount);
        string fullOutput;
        lock (output)
            fullOutput = output.ToString();
        Assert.Contains("session: demo-server", fullOutput);
        Assert.Contains("target: ops@10.0.0.9:22", fullOutput);
        Assert.Contains("helper-exit=0", fullOutput);
    }

    [Fact]
    public async Task HelperScript_SendsExecArgumentsAndReturnsOutput()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var dir = new TempDir();
        string pipeName = "termlink-test-" + Guid.NewGuid().ToString("N")[..10];
        var sessions = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        Session session = sessions.Save(new Session { Name = "helper-demo", Host = "10.0.0.8", Username = "ops" });
        string workspace = Path.Combine(dir.Path, "agent");
        AgentWorkspace.Prepare(workspace, session, sessions, pipeName, "tok-helper");

        var seen = new TaskCompletionSource<AgentPipeRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool failMode = false;
        using var server = new AgentBridgeServer(pipeName, request =>
        {
            seen.TrySetResult(request);
            return Task.FromResult(failMode
                ? AgentPipeResponse.Fail("boom")
                : AgentPipeResponse.Success(3, "remote-out\n", "remote-err\n"));
        });
        server.Start();

        string helper = Path.Combine(workspace, ".termlink", "bin", "termlink-remote.cmd");
        string cmdEnv = Environment.GetEnvironmentVariable("ComSpec") ?? @"C:\Windows\System32\cmd.exe";
        (int exitCode, string stdout, string stderr) = await RunProcessAsync(
            cmdEnv,
            $"/d /s /c \"\"{helper}\" exec --timeout 42 \"echo hello world\"\"",
            workspace);

        AgentPipeRequest request = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("tok-helper", request.Token);
        Assert.Equal("exec", request.Action);
        Assert.Equal("echo hello world", request.Command);
        Assert.Equal(42, request.TimeoutSec);
        Assert.Equal(3, exitCode);
        Assert.Contains("remote-out", stdout);
        Assert.Contains("remote-err", stderr);

        failMode = true;
        (exitCode, stdout, stderr) = await RunProcessAsync(
            cmdEnv,
            $"/d /s /c \"\"{helper}\" info\"",
            workspace);
        Assert.Equal(1, exitCode);
        Assert.Contains("boom", stderr);
        Assert.Equal("", stdout.Trim());
    }

    [Fact]
    public void Workspace_FilesCanBeListedAndReadWithinWorkspace()
    {
        using var dir = new TempDir();
        var sessions = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        var vault = new VaultService(dir.File("vault.dat"));
        var knownHosts = new KnownHostsStore(dir.File("known_hosts.json"));
        using var ssh = new SshConnectionManager(knownHosts);
        Session session = sessions.Save(new Session { Name = "ws-demo", Host = "10.0.0.6", Username = "ops" });
        using var manager = new AgentTerminalManager(ssh, sessions, vault, agentsRoot: dir.File("agents"));

        AgentWorkspaceListing before = manager.ListWorkspace(session.Id);
        Assert.False(before.Exists);
        Assert.Empty(before.Entries);

        string workspace = manager.GetWorkspaceDirectory(session.Id);
        Directory.CreateDirectory(Path.Combine(workspace, "notes"));
        Directory.CreateDirectory(Path.Combine(workspace, ".termlink"));
        Directory.CreateDirectory(Path.Combine(workspace, ".claude"));
        File.WriteAllText(Path.Combine(workspace, ".termlink", "config.json"), "{}");
        File.WriteAllText(Path.Combine(workspace, ".claude", "settings.json"), "{}");
        File.WriteAllText(Path.Combine(workspace, "CLAUDE.md"), "# notes\n");
        File.WriteAllText(Path.Combine(workspace, "notes", "todo.md"), "- item\n");
        File.WriteAllBytes(Path.Combine(workspace, "blob.bin"), new byte[] { 1, 2, 0, 3 });

        AgentWorkspaceListing listing = manager.ListWorkspace(session.Id);
        Assert.True(listing.Exists);
        Assert.Equal(workspace, listing.WorkspaceDir);
        Assert.Equal(3, listing.Entries.Count);
        Assert.Equal("notes", listing.Entries[0].Name);
        Assert.True(listing.Entries[0].IsDirectory);
        Assert.Equal("notes", listing.Entries[0].Path);
        Assert.Contains(listing.Entries, e => e.Name == "CLAUDE.md" && !e.IsDirectory && e.Path == "CLAUDE.md");
        Assert.Contains(listing.Entries, e => e.Name == "blob.bin" && e.Size == 4);
        Assert.DoesNotContain(listing.Entries, e => e.Name is ".termlink" or ".claude");

        AgentWorkspaceListing sub = manager.ListWorkspace(session.Id, "notes");
        Assert.Equal("notes", sub.Path);
        Assert.Single(sub.Entries);
        Assert.Equal("notes/todo.md", sub.Entries[0].Path);

        AgentWorkspaceFile md = manager.ReadWorkspaceFile(session.Id, "CLAUDE.md");
        Assert.False(md.Binary);
        Assert.False(md.Truncated);
        Assert.Equal("# notes\n", md.Content);
        Assert.Equal("- item\n", manager.ReadWorkspaceFile(session.Id, "notes/todo.md").Content);

        AgentWorkspaceFile binary = manager.ReadWorkspaceFile(session.Id, "blob.bin");
        Assert.True(binary.Binary);
        Assert.Equal("", binary.Content);

        byte[] pngBytes = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        File.WriteAllBytes(Path.Combine(workspace, "logo.png"), pngBytes);
        AgentWorkspaceImage image = manager.ReadWorkspaceImage(session.Id, "logo.png");
        Assert.Equal("image/png", image.Mime);
        Assert.Equal(pngBytes.Length, image.Size);
        Assert.Equal(Convert.ToBase64String(pngBytes), image.Base64);
        Assert.Throws<ArgumentException>(() => manager.ReadWorkspaceImage(session.Id, "CLAUDE.md"));
        Assert.Throws<ArgumentException>(() => manager.ReadWorkspaceImage(session.Id, "../outside.png"));
        Assert.Throws<InvalidOperationException>(() => manager.ReadWorkspaceImage(session.Id, "missing.png"));

        Assert.Throws<ArgumentException>(() => manager.ReadWorkspaceFile(session.Id, "../outside.txt"));
        Assert.Throws<ArgumentException>(() => manager.ListWorkspace(session.Id, ".."));
        Assert.Throws<ArgumentException>(() => manager.ListWorkspace("../evil"));
        Assert.Throws<InvalidOperationException>(() => manager.ReadWorkspaceFile(session.Id, "missing.txt"));
        Assert.Throws<InvalidOperationException>(() => manager.ListWorkspace(session.Id, "missing-dir"));
        Assert.Equal(
            Path.Combine(workspace, "notes", "todo.md"),
            manager.GetWorkspaceFilePath(session.Id, "notes/todo.md"));
    }

    [Fact]
    public void History_AppendsReadsNewestFirstAndTruncates()
    {
        using var dir = new TempDir();
        string workspace = Path.Combine(dir.Path, "ws");
        string longText = new string('x', 40_000);

        AgentHistory.Append(workspace, new AgentCommandRecord
        {
            Id = "cmd_a",
            SessionId = "sess_1",
            Action = "exec",
            Time = 1000,
            Command = "uname -a",
            ExitCode = 0,
            Ok = true,
            Stdout = "Linux\n",
            DurationMs = 12,
        });
        AgentHistory.Append(workspace, new AgentCommandRecord
        {
            Id = "cmd_b",
            SessionId = "sess_1",
            Action = "exec",
            Time = 2000,
            Command = "cat big",
            ExitCode = 1,
            Ok = true,
            Stdout = longText,
            Stderr = "err",
            DurationMs = 50,
        });

        List<AgentCommandRecord> list = AgentHistory.Read(workspace, 10);
        Assert.Equal(2, list.Count);
        Assert.Equal("cmd_b", list[0].Id);
        Assert.Equal(1, list[0].ExitCode);
        Assert.Contains("记录已截断", list[0].Stdout);
        Assert.True(list[0].Stdout!.Length < longText.Length);
        Assert.Equal("err", list[0].Stderr);
        Assert.Equal("cmd_a", list[1].Id);
        Assert.Equal("Linux\n", list[1].Stdout);

        List<AgentCommandRecord> limited = AgentHistory.Read(workspace, 1);
        Assert.Single(limited);
        Assert.Equal("cmd_b", limited[0].Id);

        AgentHistory.Clear(workspace);
        Assert.Empty(AgentHistory.Read(workspace));
    }

    [Fact]
    public async Task AgentManager_RecordsRemoteCommandsInHistory()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var dir = new TempDir();
        var sessions = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        var vault = new VaultService(dir.File("vault.dat"));
        var knownHosts = new KnownHostsStore(dir.File("known_hosts.json"));
        using var ssh = new SshConnectionManager(knownHosts);
        Session session = sessions.Save(new Session { Name = "history-demo", Host = "10.0.0.7", Username = "ops" });

        string fakeClaude = dir.File("claude.cmd");
        File.WriteAllText(fakeClaude, "@echo off\r\nping -n 8 127.0.0.1 >nul\r\nexit /b 0\r\n");

        using var manager = new AgentTerminalManager(ssh, sessions, vault, agentsRoot: dir.File("agents"));
        var recorded = new TaskCompletionSource<AgentCommandRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.CommandRecorded += record => recorded.TrySetResult(record);

        AgentOpenResult result = manager.Open(session, fakeClaude, "", 100, 30);
        AgentConnectionConfig config = JsonFile.Read<AgentConnectionConfig>(
            Path.Combine(result.WorkspaceDir, ".termlink", "config.json"))!;

        using var client = new NamedPipeClientStream(".", manager.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000);
        byte[] requestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            token = config.Token,
            action = "exec",
            command = "echo hi",
            timeoutSec = 5,
        });
        await AgentBridgeServer.WriteFrameAsync(client, requestBytes, CancellationToken.None);
        byte[]? responseBytes = await AgentBridgeServer.ReadFrameAsync(client, 1024 * 1024, CancellationToken.None);
        AgentPipeResponse? response = JsonSerializer.Deserialize<AgentPipeResponse>(responseBytes!, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        });
        Assert.NotNull(response);
        Assert.False(response!.Ok);
        Assert.Contains("未配置登录密码", response.Error);

        AgentCommandRecord record = await recorded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(session.Id, record.SessionId);
        Assert.Equal("exec", record.Action);
        Assert.Equal("echo hi", record.Command);
        Assert.False(record.Ok);
        Assert.Contains("未配置登录密码", record.Error);

        List<AgentCommandRecord> history = manager.GetHistory(session.Id);
        Assert.Single(history);
        Assert.Equal(record.Id, history[0].Id);
        Assert.Equal("echo hi", history[0].Command);

        manager.ClearHistory(session.Id);
        Assert.Empty(manager.GetHistory(session.Id));
        Assert.Throws<ArgumentException>(() => manager.GetHistory("../evil"));
        manager.Disconnect(result.ConnectionId);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName, string arguments, string workingDirectory)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var process = System.Diagnostics.Process.Start(startInfo)!;
        process.StandardInput.Close();
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await process.WaitForExitAsync(cts.Token);
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }
}

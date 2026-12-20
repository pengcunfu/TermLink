using System.Text;
using TermLink.Core.KnownHosts;
using TermLink.Core.Ssh;

namespace TermLink.Tests;

/// <summary>
/// 端到端 SSH 集成测试：需要先启动 scripts/ssh-test-server.py 并设置环境变量
/// TERMLINK_SSH_TEST_PORT / TERMLINK_SSH_TEST_USER / TERMLINK_SSH_TEST_PASSWORD；
/// 未设置时直接通过（本地与 CI 无测试服务器时不阻塞）。
/// </summary>
public class SshIntegrationTests
{
    [Fact]
    public async Task ConnectsAuthenticatesEchoesAndDisconnects()
    {
        string? portText = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_PORT");
        if (string.IsNullOrWhiteSpace(portText) || !int.TryParse(portText, out int port))
            return;
        string user = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_USER") ?? "test";
        string password = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_PASSWORD") ?? "test123";

        using var dir = new TempDir();
        var knownHosts = new KnownHostsStore(dir.File("known_hosts.json"));
        using var manager = new SshConnectionManager(knownHosts);

        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new StringBuilder();
        var outputReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        HostKeyPromptRequest? promptSeen = null;

        manager.StateChanged += e =>
        {
            if (e.State == "connected") connected.TrySetResult(true);
            if (e.State is "failed" or "disconnected")
            {
                if (e.State == "failed") connected.TrySetException(new InvalidOperationException(e.Message ?? "failed"));
                disconnected.TrySetResult(e.Message);
            }
        };
        manager.DataReceived += e =>
        {
            string text = Encoding.UTF8.GetString(e.Data);
            lock (output)
            {
                output.Append(text);
                if (output.ToString().Contains("ECHO:ping-termlink", StringComparison.Ordinal))
                    outputReceived.TrySetResult(true);
            }
            manager.Acknowledge(e.ConnectionId, e.Data.Length);
        };
        manager.HostKeyPromptHandler = request =>
        {
            promptSeen = request;
            return Task.FromResult(true);
        };

        string connectionId = manager.Connect(new SshConnectRequest
        {
            SessionId = "sess_test",
            Target = new SshConnectTarget
            {
                Host = "127.0.0.1",
                Port = port,
                Username = user,
                AuthType = "password",
                Password = password,
                KeepAlive = true,
                KeepAliveIntervalSec = 30,
            },
            TerminalType = "xterm-256color",
            Cols = 100,
            Rows = 30,
        });

        Task completed = await Task.WhenAny(connected.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.True(ReferenceEquals(completed, connected.Task), "等待 SSH 连接超时");
        await connected.Task;

        Assert.NotNull(promptSeen);
        Assert.Equal("127.0.0.1", promptSeen!.Host);
        Assert.Equal(port, promptSeen.Port);
        Assert.Equal("unknown", promptSeen.Verdict);
        Assert.StartsWith("SHA256:", promptSeen.Fingerprint);

        // 主机指纹已写入 known_hosts
        HostKeyCheckResult check = knownHosts.Check("127.0.0.1", port, promptSeen.KeyType, promptSeen.Fingerprint);
        Assert.Equal(HostKeyVerdict.Trusted, check.Verdict);

        // 等待欢迎语到达后写入输入，验证回显与 resize
        await Task.Delay(300);
        Assert.True(manager.Resize(connectionId, 120, 40));
        Assert.True(manager.WriteText(connectionId, "ping-termlink\n", "utf-8"));

        Task echoed = await Task.WhenAny(outputReceived.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(ReferenceEquals(echoed, outputReceived.Task), $"未收到回显，当前输出：{output}");
        lock (output)
            Assert.Contains("Welcome to TermLink test SSH", output.ToString());

        // GBK 编码输入不应抛异常
        Assert.True(manager.WriteText(connectionId, "中文\n", "gbk"));

        Assert.True(manager.Disconnect(connectionId));
        Task ended = await Task.WhenAny(disconnected.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(ReferenceEquals(ended, disconnected.Task), "等待断开超时");
        Assert.False(string.IsNullOrEmpty(await disconnected.Task));
    }

    [Fact]
    public async Task RejectedHostKeyFailsConnection()
    {
        string? portText = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_PORT");
        if (string.IsNullOrWhiteSpace(portText) || !int.TryParse(portText, out int port))
            return;
        string user = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_USER") ?? "test";
        string password = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_PASSWORD") ?? "test123";

        using var dir = new TempDir();
        var knownHosts = new KnownHostsStore(dir.File("known_hosts.json"));
        using var manager = new SshConnectionManager(knownHosts);
        var failed = new TaskCompletionSource<SshStateEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StateChanged += e =>
        {
            if (e.State == "failed")
                failed.TrySetResult(e);
        };
        manager.HostKeyPromptHandler = _ => Task.FromResult(false);

        manager.Connect(new SshConnectRequest
        {
            SessionId = "sess_reject",
            Target = new SshConnectTarget
            {
                Host = "127.0.0.1",
                Port = port,
                Username = user,
                AuthType = "password",
                Password = password,
            },
        });

        Task completed = await Task.WhenAny(failed.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.True(ReferenceEquals(completed, failed.Task), "等待连接失败超时");
        SshStateEvent evt = await failed.Task;
        Assert.Contains("未信任主机指纹", evt.Message);
        Assert.Empty(knownHosts.List());
    }
}

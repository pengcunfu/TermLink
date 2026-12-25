using TermLink.Core.Agent;
using TermLink.Core.KnownHosts;
using TermLink.Core.Sessions;
using TermLink.Core.Sftp;
using TermLink.Core.Ssh;
using TermLink.Core.Vault;

namespace TermLink.Tests;

/// <summary>
/// Agent 远程执行集成测试：复用 scripts/ssh-test-server.py（需设置 TERMLINK_SSH_TEST_PORT 等环境变量）。
/// 未设置时直接通过。
/// </summary>
public class AgentIntegrationTests
{
    [Fact]
    public async Task ExecutesCommandsUploadsAndDownloadsThroughSessionCredentials()
    {
        string? portText = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_PORT");
        if (string.IsNullOrWhiteSpace(portText) || !int.TryParse(portText, out int port))
            return;
        string user = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_USER") ?? "test";
        string password = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_PASSWORD") ?? "test123";

        using var dir = new TempDir();
        var sessions = new SessionStore(dir.File("sessions.json"), dir.File("backups"));
        var vault = new VaultService(dir.File("vault.dat"));
        vault.SetSecret("cred_test", "password", password, "test password");
        Session session = sessions.Save(new Session
        {
            Name = "test-agent",
            Host = "127.0.0.1",
            Port = port,
            Username = user,
            Auth = new AuthConfig { Type = "password", PasswordRef = SecretRef.Create("cred_test") },
        });
        var knownHosts = new KnownHostsStore(dir.File("known_hosts.json"));
        using var ssh = new SshConnectionManager(knownHosts);
        int prompts = 0;
        ssh.HostKeyPromptHandler = _ =>
        {
            Interlocked.Increment(ref prompts);
            return Task.FromResult(true);
        };

        using var remote = new AgentRemoteSession(ssh, sessions, vault, "agentconn_test", session.Id);

        AgentPipeResponse ok = await remote.ExecuteAsync("echo hello", 10);
        Assert.True(ok.Ok, ok.Error);
        Assert.Equal(0, ok.ExitCode);
        Assert.Contains("EXEC:echo hello", ok.Stdout);

        AgentPipeResponse fail = await remote.ExecuteAsync("fail-with-stderr", 10);
        Assert.True(fail.Ok, fail.Error);
        Assert.Equal(2, fail.ExitCode);
        Assert.Contains("EXEC:fail-with-stderr", fail.Stdout);
        Assert.Contains("EXEC-ERR", fail.Stderr);
        Assert.Equal(1, prompts);

        // 同一 Agent 会话复用 SSH 连接：后续命令不再触发主机指纹确认
        AgentPipeResponse again = await remote.ExecuteAsync("echo reuse", 10);
        Assert.True(again.Ok, again.Error);
        Assert.Equal(0, again.ExitCode);
        Assert.Contains("EXEC:echo reuse", again.Stdout);
        Assert.Equal(1, prompts);

        string remoteFile = $"/agent-upload-{Guid.NewGuid():N}.txt";
        string localFile = Path.Combine(dir.Path, "upload.txt");
        string content = "hello agent sftp\n中文内容\n";
        File.WriteAllText(localFile, content);
        string uploaded = await remote.UploadAsync(localFile, remoteFile);
        Assert.Contains("uploaded", uploaded);

        string downloaded = Path.Combine(dir.Path, "download.txt");
        string result = await remote.DownloadAsync(remoteFile, downloaded);
        Assert.Contains("downloaded", result);
        Assert.Equal(content, File.ReadAllText(downloaded));

        // SFTP 面板绑定到 AI Agent 标签的连接时，通过外部客户端工厂复用同一会话凭据
        using var sftpService = new SftpService(ssh);
        sftpService.RegisterExternalClientFactory(connectionId =>
            connectionId == "agentconn_test" ? remote.CreateSftpClient() : null);
        string home = sftpService.Open("agentconn_test");
        SftpListResult listing = sftpService.List("agentconn_test", home);
        Assert.NotEmpty(listing.Path);
        Assert.Throws<InvalidOperationException>(() => sftpService.Open("unknown_connection"));
    }
}

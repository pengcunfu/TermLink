using System.Collections.Concurrent;
using TermLink.Core.KnownHosts;
using TermLink.Core.Sftp;
using TermLink.Core.Ssh;

namespace TermLink.Tests;

/// <summary>
/// SFTP 集成测试：复用 scripts/ssh-test-server.py（需设置 TERMLINK_SSH_TEST_PORT 等环境变量）。
/// 未设置时直接通过。
/// </summary>
public class SftpIntegrationTests
{
    [Fact]
    public async Task ListsUploadsDownloadsAndRemovesFiles()
    {
        string? portText = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_PORT");
        if (string.IsNullOrWhiteSpace(portText) || !int.TryParse(portText, out int port))
            return;
        string user = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_USER") ?? "test";
        string password = Environment.GetEnvironmentVariable("TERMLINK_SSH_TEST_PASSWORD") ?? "test123";

        using var dir = new TempDir();
        var knownHosts = new KnownHostsStore(dir.File("known_hosts.json"));
        using var manager = new SshConnectionManager(knownHosts);
        using var sftp = new SftpService(manager);

        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.StateChanged += e =>
        {
            if (e.State == "connected") connected.TrySetResult(true);
            if (e.State == "failed") connected.TrySetException(new InvalidOperationException(e.Message ?? "failed"));
        };
        manager.HostKeyPromptHandler = _ => Task.FromResult(true);

        var completions = new ConcurrentDictionary<string, TaskCompletionSource<SftpTransferInfo>>();
        sftp.TransferCompleted += t =>
        {
            completions.GetOrAdd(t.TransferId, _ => new TaskCompletionSource<SftpTransferInfo>(TaskCreationOptions.RunContinuationsAsynchronously))
                .TrySetResult(t);
        };

        string connectionId = manager.Connect(new SshConnectRequest
        {
            SessionId = "sess_sftp",
            Target = new SshConnectTarget
            {
                Host = "127.0.0.1",
                Port = port,
                Username = user,
                AuthType = "password",
                Password = password,
            },
        });

        Task completed = await Task.WhenAny(connected.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.True(ReferenceEquals(completed, connected.Task), "等待 SSH 连接超时");
        await connected.Task;

        string home = sftp.Open(connectionId);
        Assert.StartsWith("/", home);

        byte[] payload = new byte[256 * 1024];
        new Random(42).NextBytes(payload);
        string localSource = dir.File("upload.bin");
        await File.WriteAllBytesAsync(localSource, payload);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        string fileName = $"upload-{suffix}.bin";
        string remoteFile = SftpService.CombineRemotePath(home, fileName);
        string uploadId = sftp.StartUpload(connectionId, localSource, remoteFile, overwrite: false);
        SftpTransferInfo uploaded = await WaitDone(uploadId);
        Assert.Equal("done", uploaded.State);
        Assert.Equal(payload.Length, uploaded.TransferredBytes);

        SftpListResult listing = sftp.List(connectionId, home);
        SftpEntryInfo? entry = listing.Entries.FirstOrDefault(e => e.Name == fileName);
        Assert.NotNull(entry);
        Assert.False(entry!.IsDirectory);
        Assert.Equal(payload.Length, entry.Size);
        Assert.Equal(10, entry.Permissions.Length);

        // 上传同名文件且未允许覆盖时应拒绝
        Assert.Throws<InvalidOperationException>(() => sftp.StartUpload(connectionId, localSource, remoteFile, overwrite: false));

        // 新建目录 → 重命名 → 递归删除
        string remoteDir = SftpService.CombineRemotePath(home, $"docs-{suffix}");
        sftp.Mkdir(connectionId, remoteDir);
        sftp.Rename(connectionId, remoteDir, SftpService.CombineRemotePath(home, $"docs2-{suffix}"));
        string renamedDir = SftpService.CombineRemotePath(home, $"docs2-{suffix}");
        string innerId = sftp.StartUpload(connectionId, localSource, SftpService.CombineRemotePath(renamedDir, "inner.bin"), overwrite: true);
        Assert.Equal("done", (await WaitDone(innerId)).State);
        SftpListResult dirListing = sftp.List(connectionId, renamedDir);
        Assert.Contains(dirListing.Entries, e => e.Name == "inner.bin");
        SftpRemoveResult removedDir = sftp.Remove(connectionId, new[] { renamedDir }, recursive: true);
        Assert.Equal(1, removedDir.Removed);
        Assert.Empty(removedDir.Failed);

        // 下载并校验内容
        string localTarget = dir.File("download.bin");
        string downloadId = sftp.StartDownload(connectionId, remoteFile, localTarget);
        SftpTransferInfo downloaded = await WaitDone(downloadId);
        Assert.Equal("done", downloaded.State);
        Assert.Equal(payload, await File.ReadAllBytesAsync(localTarget));

        // 删除远端文件
        SftpRemoveResult removed = sftp.Remove(connectionId, new[] { remoteFile }, recursive: false);
        Assert.Equal(1, removed.Removed);
        Assert.DoesNotContain(sftp.List(connectionId, home).Entries, e => e.Name == fileName);

        Assert.True(manager.Disconnect(connectionId));

        async Task<SftpTransferInfo> WaitDone(string transferId)
        {
            var tcs = completions.GetOrAdd(transferId, _ => new TaskCompletionSource<SftpTransferInfo>(TaskCreationOptions.RunContinuationsAsynchronously));
            Task done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(20)));
            Assert.True(ReferenceEquals(done, tcs.Task), $"等待传输 {transferId} 完成超时");
            return await tcs.Task;
        }
    }

    [Fact]
    public void NormalizesRemotePaths()
    {
        Assert.Equal("/", SftpService.NormalizeRemotePath(null));
        Assert.Equal("/", SftpService.NormalizeRemotePath(""));
        Assert.Equal("/root", SftpService.NormalizeRemotePath("~", "/root"));
        Assert.Equal("/root/a/b", SftpService.NormalizeRemotePath("~/a/b", "/root"));
        Assert.Equal("/a/c", SftpService.NormalizeRemotePath("/a/b/../c/"));
        Assert.Equal("/a/b", SftpService.NormalizeRemotePath("/a//b"));
        Assert.Equal("/a/b", SftpService.CombineRemotePath("/a/", "b"));
        Assert.Equal("/a/b", SftpService.CombineRemotePath("/a", "/b"));
        Assert.Equal("/a", SftpService.ParentRemotePath("/a/b"));
        Assert.Equal("/", SftpService.ParentRemotePath("/a"));
        Assert.Equal("/", SftpService.ParentRemotePath("/"));
        Assert.Equal("b", SftpService.FileNameOf("/a/b"));
    }
}

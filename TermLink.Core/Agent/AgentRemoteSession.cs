using Renci.SshNet;
using Renci.SshNet.Common;
using TermLink.Core.Sessions;
using TermLink.Core.Ssh;
using TermLink.Core.Vault;

namespace TermLink.Core.Agent;

/// <summary>
/// Agent 的远端执行通道：按需用 TermLink 会话配置建立 SSH 连接链（含跳板机 / 代理 / 主机指纹校验），
/// 凭据只在 Core 内存中使用，不暴露给 Claude Code 进程。exec 与文件操作串行执行，SFTP 面板可并发创建独立通道。
/// </summary>
internal sealed class AgentRemoteSession : IDisposable
{
    private const int MaxOutputChars = 1_000_000;

    private readonly SshConnectionManager _ssh;
    private readonly SessionStore _sessions;
    private readonly VaultService _vault;
    private readonly string _connectionId;
    private readonly string _sessionId;
    private readonly SemaphoreSlim _execGate = new(1, 1);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private SshChain? _chain;
    private int _disposed;

    public AgentRemoteSession(
        SshConnectionManager ssh,
        SessionStore sessions,
        VaultService vault,
        string connectionId,
        string sessionId)
    {
        _ssh = ssh;
        _sessions = sessions;
        _vault = vault;
        _connectionId = connectionId;
        _sessionId = sessionId;
    }

    public async Task<AgentPipeResponse> ExecuteAsync(string command, int timeoutSeconds)
    {
        int timeout = Math.Clamp(timeoutSeconds <= 0 ? 60 : timeoutSeconds, 5, 3600);
        await _execGate.WaitAsync().ConfigureAwait(false);
        try
        {
            SshChain chain;
            try
            {
                chain = await EnsureConnectedAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return AgentPipeResponse.Fail($"无法连接服务器：{ex.Message}");
            }

            return await Task.Run(() =>
            {
                try
                {
                    using SshCommand sshCommand = chain.Client.CreateCommand(command);
                    sshCommand.CommandTimeout = TimeSpan.FromSeconds(timeout);
                    string stdout = sshCommand.Execute() ?? "";
                    string stderr = sshCommand.Error ?? "";
                    int exitCode = sshCommand.ExitStatus ?? -1;
                    return AgentPipeResponse.Success(exitCode, Truncate(stdout), Truncate(stderr));
                }
                catch (SshOperationTimeoutException)
                {
                    ResetChain();
                    return AgentPipeResponse.Fail($"命令执行超时（{timeout} 秒）");
                }
                catch (Exception ex)
                {
                    ResetChain();
                    return AgentPipeResponse.Fail($"远端命令执行失败：{ex.Message}");
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _execGate.Release();
        }
    }

    public async Task<string> UploadAsync(string localPath, string remotePath)
    {
        await _execGate.WaitAsync().ConfigureAwait(false);
        try
        {
            SshChain chain = await EnsureConnectedForFileAsync().ConfigureAwait(false);
            return await Task.Run(() =>
            {
                try
                {
                    using SftpClient sftp = chain.CreateSftpClient();
                    using FileStream stream = File.OpenRead(localPath);
                    long length = stream.Length;
                    sftp.UploadFile(stream, remotePath, canOverride: true);
                    return $"uploaded {localPath} -> {remotePath} ({length} bytes)";
                }
                catch (Exception ex)
                {
                    ResetChain();
                    throw new InvalidOperationException($"上传失败：{ex.Message}");
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _execGate.Release();
        }
    }

    public async Task<string> DownloadAsync(string remotePath, string localPath)
    {
        await _execGate.WaitAsync().ConfigureAwait(false);
        try
        {
            SshChain chain = await EnsureConnectedForFileAsync().ConfigureAwait(false);
            return await Task.Run(() =>
            {
                try
                {
                    using SftpClient sftp = chain.CreateSftpClient();
                    string? dir = Path.GetDirectoryName(localPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    using FileStream stream = File.Create(localPath);
                    sftp.DownloadFile(remotePath, stream);
                    return $"downloaded {remotePath} -> {localPath} ({stream.Length} bytes)";
                }
                catch (Exception ex)
                {
                    ResetChain();
                    throw new InvalidOperationException($"下载失败：{ex.Message}");
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            _execGate.Release();
        }
    }

    /// <summary>
    /// 为 SFTP 面板创建独立 SFTP 通道（不占用 exec 串行锁，长命令执行期间也可浏览文件）。
    /// 由 SftpService 在后台线程调用，阻塞式建链。
    /// </summary>
    public SftpClient CreateSftpClient()
    {
        SshChain chain = EnsureConnectedSync();
        return chain.CreateSftpClient();
    }

    private async Task<SshChain> EnsureConnectedForFileAsync()
    {
        try
        {
            return await EnsureConnectedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"无法连接服务器：{ex.Message}");
        }
    }

    private async Task<SshChain> EnsureConnectedAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(AgentRemoteSession));
        SshChain? existing = _chain;
        if (existing is not null && existing.Client.IsConnected)
            return existing;
        // 在后台线程建链：连接期间可能触发主机指纹/键盘交互确认（需要等待界面响应）
        return await Task.Run(EnsureConnectedSync).ConfigureAwait(false);
    }

    private SshChain EnsureConnectedSync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(AgentRemoteSession));
        SshChain? existing = _chain;
        if (existing is not null && existing.Client.IsConnected)
            return existing;

        _connectGate.Wait();
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(AgentRemoteSession));
            existing = _chain;
            if (existing is not null && existing.Client.IsConnected)
                return existing;

            SshChain? stale = _chain;
            _chain = null;
            try { stale?.Dispose(); } catch { }

            Sessions.Session session = _sessions.Get(_sessionId)
                ?? throw new InvalidOperationException("会话已被删除");
            SshConnectRequest request = SshRequestFactory.Build(session, _sessions, _vault);
            SshChain chain = SshChain.Connect(_ssh, _connectionId, request);
            if (Volatile.Read(ref _disposed) != 0)
            {
                chain.Dispose();
                throw new ObjectDisposedException(nameof(AgentRemoteSession));
            }
            _chain = chain;
            return chain;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private void ResetChain()
    {
        _connectGate.Wait();
        try
        {
            SshChain? chain = _chain;
            _chain = null;
            try { chain?.Dispose(); } catch { }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private static string Truncate(string text)
    {
        if (text.Length <= MaxOutputChars)
            return text;
        return text[..MaxOutputChars] + $"\n...[输出过长，已截断，共 {text.Length} 个字符]";
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try
        {
            ResetChain();
        }
        catch
        {
            // 退出时忽略
        }
    }
}

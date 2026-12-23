using System.Net;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace TermLink.Core.Ssh;

/// <summary>一条 SSH 终端连接：负责跳板链、代理、认证、Shell 读写与输出流控。</summary>
internal sealed class SshConnection : IDisposable
{
    private const long HighWaterBytes = 4 * 1024 * 1024;
    private const long LowWaterBytes = 1024 * 1024;

    private readonly SshConnectionManager _manager;
    private readonly object _ackGate = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<SshClient> _jumpClients = new();
    private readonly List<ForwardedPortLocal> _jumpForwards = new();
    private SshClient? _client;
    private ShellStream? _shell;
    private string _connectHost = "";
    private int _connectPort;
    private string _realHost = "";
    private int _realPort;
    private bool _applyProxy;
    private long _unackedBytes;
    private int _hostKeyRejected;
    private int _closed;
    private int _disconnectedRaised;

    public SshConnection(SshConnectionManager manager, string id, SshConnectRequest request)
    {
        _manager = manager;
        Id = id;
        Request = request;
    }

    public string Id { get; }
    public SshConnectRequest Request { get; }

    public void Start()
    {
        _ = Task.Factory.StartNew(
            ConnectCore,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private void ConnectCore()
    {
        RaiseState("connecting", null);
        try
        {
            SshConnectTarget target = Request.Target;
            string connectHost = target.Host;
            int connectPort = target.Port;

            for (int i = 0; i < Request.JumpHosts.Count; i++)
            {
                SshConnectTarget hop = Request.JumpHosts[i];
                bool direct = connectHost == hop.Host && connectPort == hop.Port;
                SshClient hopClient = ConnectClient(hop, connectHost, connectPort, hop.Host, hop.Port, applyProxy: direct);
                _jumpClients.Add(hopClient);

                SshConnectTarget next = i + 1 < Request.JumpHosts.Count ? Request.JumpHosts[i + 1] : target;
                int localPort = AllocateFreePort();
                var forward = new ForwardedPortLocal("127.0.0.1", (uint)localPort, next.Host, (uint)next.Port);
                hopClient.AddForwardedPort(forward);
                forward.Start();
                _jumpForwards.Add(forward);

                connectHost = "127.0.0.1";
                connectPort = localPort;
            }

            bool targetDirect = connectHost == target.Host && connectPort == target.Port;
            _connectHost = connectHost;
            _connectPort = connectPort;
            _realHost = target.Host;
            _realPort = target.Port;
            _applyProxy = targetDirect;
            _client = ConnectClient(target, connectHost, connectPort, target.Host, target.Port, applyProxy: targetDirect);

            _shell = _client.CreateShellStream(
                Request.TerminalType,
                (uint)Math.Max(1, Request.Cols),
                (uint)Math.Max(1, Request.Rows),
                0,
                0,
                32768);

            RaiseState("connected", null);

            if (!string.IsNullOrWhiteSpace(Request.StartupCommand))
                Write(Encoding.UTF8.GetBytes(Request.StartupCommand.Replace("\r\n", "\n") + "\n"));

            ReadLoop();
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            string message = DescribeError(ex);
            Cleanup();
            RaiseState("failed", message);
        }
        catch (Exception)
        {
            Cleanup();
            RaiseDisconnected("连接已断开");
        }
    }

    private SshClient ConnectClient(
        SshConnectTarget target,
        string connectHost,
        int connectPort,
        string realHost,
        int realPort,
        bool applyProxy)
    {
        ConnectionInfo info = BuildConnectionInfo(target, connectHost, connectPort, applyProxy);

        var client = new SshClient(info);
        if (target.KeepAlive && target.KeepAliveIntervalSec > 0)
            client.KeepAliveInterval = TimeSpan.FromSeconds(Math.Clamp(target.KeepAliveIntervalSec, 5, 3600));

        client.HostKeyReceived += (_, e) => VerifyHostKey(realHost, realPort, e);
        client.Connect();
        return client;
    }

    private ConnectionInfo BuildConnectionInfo(
        SshConnectTarget target,
        string connectHost,
        int connectPort,
        bool applyProxy)
    {
        AuthenticationMethod[] authMethods = BuildAuthMethods(target);
        ProxyTypes proxyType = ProxyTypes.None;
        string? proxyHost = null;
        int proxyPort = 0;
        string? proxyUser = null;
        string? proxyPassword = null;

        if (applyProxy && !string.IsNullOrWhiteSpace(target.ProxyType)
            && !target.ProxyType.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            proxyType = target.ProxyType switch
            {
                "socks4" => ProxyTypes.Socks4,
                "socks5" => ProxyTypes.Socks5,
                "http" => ProxyTypes.Http,
                _ => ProxyTypes.None,
            };
            if (proxyType != ProxyTypes.None)
            {
                proxyHost = target.ProxyHost;
                proxyPort = target.ProxyPort;
                proxyUser = target.ProxyUsername;
                proxyPassword = target.ProxyPassword;
            }
        }

        ConnectionInfo info = proxyType == ProxyTypes.None
            ? new ConnectionInfo(connectHost, connectPort, target.Username, authMethods)
            : new ConnectionInfo(connectHost, connectPort, target.Username, proxyType, proxyHost!, proxyPort, proxyUser, proxyPassword, authMethods);
        info.Timeout = TimeSpan.FromSeconds(Math.Clamp(target.TimeoutSeconds, 5, 120));
        return info;
    }

    /// <summary>
    /// 为当前连接创建独立的 SFTP 通道：复用同一目标地址（含跳板转发与代理）、认证方式与主机指纹校验。
    /// </summary>
    internal SftpClient CreateSftpClient()
    {
        SshClient? client = _client;
        if (client is null || !client.IsConnected)
            throw new InvalidOperationException("SSH 连接尚未就绪");

        ConnectionInfo info = BuildConnectionInfo(Request.Target, _connectHost, _connectPort, _applyProxy);
        var sftp = new SftpClient(info);
        if (Request.Target.KeepAlive && Request.Target.KeepAliveIntervalSec > 0)
            sftp.KeepAliveInterval = TimeSpan.FromSeconds(Math.Clamp(Request.Target.KeepAliveIntervalSec, 5, 3600));
        sftp.HostKeyReceived += (_, e) => VerifyHostKey(_realHost, _realPort, e);
        try
        {
            sftp.Connect();
            return sftp;
        }
        catch
        {
            try { sftp.Dispose(); } catch { }
            throw;
        }
    }

    private AuthenticationMethod[] BuildAuthMethods(SshConnectTarget target)
    {
        switch (target.AuthType)
        {
            case "publicKey":
            {
                if (string.IsNullOrWhiteSpace(target.PrivateKeyContent))
                    throw new InvalidOperationException("未配置私钥");
                byte[] keyBytes = Encoding.UTF8.GetBytes(target.PrivateKeyContent);
                PrivateKeyFile keyFile;
                if (string.IsNullOrEmpty(target.Passphrase))
                {
                    keyFile = new PrivateKeyFile(new MemoryStream(keyBytes));
                }
                else
                {
                    keyFile = new PrivateKeyFile(new MemoryStream(keyBytes), target.Passphrase);
                }
                return new AuthenticationMethod[]
                {
                    new PrivateKeyAuthenticationMethod(target.Username, new IPrivateKeySource[] { keyFile }),
                };
            }
            case "keyboardInteractive":
            {
                var method = new KeyboardInteractiveAuthenticationMethod(target.Username);
                method.AuthenticationPrompt += (_, e) =>
                {
                    var prompts = e.Prompts
                        .Select(p => new AuthPromptItem { Prompt = p.Request, Echo = p.IsEchoed })
                        .ToList();
                    string[]? responses = _manager.AskAuthPrompt(new AuthPromptRequest
                    {
                        ConnectionId = Id,
                        Instruction = e.Instruction,
                        Prompts = prompts,
                    });
                    for (int i = 0; i < e.Prompts.Count; i++)
                        e.Prompts[i].Response = responses is not null && i < responses.Length ? responses[i] ?? "" : "";
                };
                return new AuthenticationMethod[] { method };
            }
            default:
            {
                if (target.Password is null)
                    throw new InvalidOperationException("未配置登录密码");
                return new AuthenticationMethod[] { new PasswordAuthenticationMethod(target.Username, target.Password) };
            }
        }
    }

    private void VerifyHostKey(string realHost, int realPort, HostKeyEventArgs e)
    {
        string fingerprint = KnownHosts.KnownHostsStore.ComputeFingerprint(e.HostKey);
        string keyType = string.IsNullOrWhiteSpace(e.HostKeyName) ? "unknown" : e.HostKeyName;
        KnownHosts.HostKeyCheckResult check = _manager.KnownHosts.Check(realHost, realPort, keyType, fingerprint);

        if (check.Verdict == KnownHosts.HostKeyVerdict.Trusted)
        {
            e.CanTrust = true;
            return;
        }

        bool accept = _manager.AskHostKey(new HostKeyPromptRequest
        {
            ConnectionId = Id,
            Host = realHost,
            Port = realPort,
            KeyType = keyType,
            Fingerprint = fingerprint,
            Verdict = check.Verdict == KnownHosts.HostKeyVerdict.Changed ? "changed" : "unknown",
            ExistingFingerprint = check.Existing?.Fingerprint,
        });

        if (accept)
        {
            _manager.KnownHosts.Trust(realHost, realPort, keyType, fingerprint, Convert.ToBase64String(e.HostKey));
            e.CanTrust = true;
        }
        else
        {
            Interlocked.Exchange(ref _hostKeyRejected, 1);
            e.CanTrust = false;
        }
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[32768];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                ShellStream? shell = _shell;
                if (shell is null)
                    break;
                int read = shell.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;

                byte[] chunk = buffer.AsSpan(0, read).ToArray();
                Interlocked.Add(ref _unackedBytes, read);
                _manager.RaiseData(new SshDataEvent { ConnectionId = Id, Data = chunk });
                WaitForAck();
            }
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            Cleanup();
            RaiseDisconnected(DescribeError(ex));
            return;
        }
        catch (Exception)
        {
            // 主动断开触发的异常
        }

        Cleanup();
        RaiseDisconnected(_cts.IsCancellationRequested ? "已断开连接" : "连接已被远端关闭");
    }

    private void WaitForAck()
    {
        lock (_ackGate)
        {
            while (Volatile.Read(ref _unackedBytes) > HighWaterBytes && !_cts.IsCancellationRequested)
                Monitor.Wait(_ackGate, 100);
        }
    }

    public void Acknowledge(long bytes)
    {
        long remaining = Interlocked.Add(ref _unackedBytes, -Math.Max(0, bytes));
        if (remaining < 0)
        {
            Interlocked.Exchange(ref _unackedBytes, 0);
            remaining = 0;
        }
        lock (_ackGate)
        {
            if (remaining < LowWaterBytes)
                Monitor.PulseAll(_ackGate);
        }
    }

    public void Write(byte[] data)
    {
        if (data.Length == 0)
            return;
        ShellStream? shell = _shell;
        if (shell is null)
            return;
        try
        {
            shell.Write(data, 0, data.Length);
            shell.Flush();
        }
        catch (Exception ex)
        {
            _manager.RaiseState(new SshStateEvent
            {
                ConnectionId = Id,
                SessionId = Request.SessionId,
                State = "disconnected",
                Message = "写入失败：" + ex.Message,
            });
        }
    }

    public void Resize(int cols, int rows)
    {
        ShellStream? shell = _shell;
        if (shell is null || cols <= 0 || rows <= 0)
            return;
        try
        {
            shell.ChangeWindowSize((uint)cols, (uint)rows, 0, 0);
        }
        catch
        {
            // 连接已关闭时忽略
        }
    }

    public void Disconnect()
    {
        _cts.Cancel();
        lock (_ackGate)
            Monitor.PulseAll(_ackGate);
        try
        {
            _shell?.Close();
        }
        catch
        {
            // ignore
        }
        Cleanup();
        RaiseDisconnected("已断开连接");
    }

    private void Cleanup()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
            return;
        try { _shell?.Dispose(); } catch { }
        _shell = null;
        try { _client?.Disconnect(); } catch { }
        try { _client?.Dispose(); } catch { }
        _client = null;
        for (int i = _jumpForwards.Count - 1; i >= 0; i--)
        {
            try { _jumpForwards[i].Stop(); } catch { }
            try { _jumpForwards[i].Dispose(); } catch { }
        }
        _jumpForwards.Clear();
        for (int i = _jumpClients.Count - 1; i >= 0; i--)
        {
            try { _jumpClients[i].Disconnect(); } catch { }
            try { _jumpClients[i].Dispose(); } catch { }
        }
        _jumpClients.Clear();
    }

    private void RaiseState(string state, string? message) =>
        _manager.RaiseState(new SshStateEvent
        {
            ConnectionId = Id,
            SessionId = Request.SessionId,
            State = state,
            Message = message,
        });

    private void RaiseDisconnected(string message)
    {
        if (Interlocked.Exchange(ref _disconnectedRaised, 1) == 1)
            return;
        RaiseState("disconnected", message);
    }

    private string DescribeError(Exception ex)
    {
        if (Volatile.Read(ref _hostKeyRejected) == 1)
            return "未信任主机指纹，已取消连接";
        return ex switch
        {
            SshAuthenticationException => "认证失败：" + CleanMessage(ex.Message),
            ProxyException => "代理连接失败：" + CleanMessage(ex.Message),
            SshOperationTimeoutException => "连接超时，请检查网络与主机地址",
            TimeoutException => "连接超时，请检查网络与主机地址",
            SocketException => "网络错误：" + ex.Message,
            SshPassPhraseNullOrEmptyException => "私钥已加密，需要提供口令",
            SshConnectionException => "连接失败：" + CleanMessage(ex.Message),
            InvalidOperationException => ex.Message,
            _ => ex.Message,
        };
    }

    private static string CleanMessage(string message) =>
        string.IsNullOrWhiteSpace(message) ? "未知错误" : message.Replace("\r", " ").Replace("\n", " ").Trim();

    private static int AllocateFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void Dispose()
    {
        _cts.Cancel();
        Cleanup();
        _cts.Dispose();
    }
}

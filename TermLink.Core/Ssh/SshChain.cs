using System.Net;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using TermLink.Core.Sessions;

namespace TermLink.Core.Ssh;

/// <summary>用户拒绝了主机指纹（首次连接或指纹变化），连接被主动取消。</summary>
internal sealed class HostKeyRejectedException : Exception
{
    public HostKeyRejectedException() : base("未信任主机指纹，已取消连接")
    {
    }
}

/// <summary>
/// 一条已建立的 SSH 连接链（含跳板机逐跳本地回环转发与代理）：持有目标 SshClient，
/// 可派生独立执行通道与 SFTP 通道。终端会话与 AI Agent 远程执行共用这套建链与主机指纹校验逻辑。
/// </summary>
internal sealed class SshChain : IDisposable
{
    private readonly SshConnectionManager _manager;
    private readonly List<SshClient> _jumpClients = new();
    private readonly List<ForwardedPortLocal> _jumpForwards = new();
    private int _disposed;

    private SshChain(SshConnectionManager manager, string connectionId, SshConnectRequest request)
    {
        _manager = manager;
        ConnectionId = connectionId;
        Request = request;
    }

    public string ConnectionId { get; }
    public SshConnectRequest Request { get; }
    public SshConnectTarget Target => Request.Target;
    public SshClient Client { get; private set; } = null!;
    public string ConnectHost { get; private set; } = "";
    public int ConnectPort { get; private set; }
    public bool ApplyProxy { get; private set; }
    public string RealHost { get; private set; } = "";
    public int RealPort { get; private set; }
    public bool HostKeyRejected { get; private set; }

    public static SshChain Connect(SshConnectionManager manager, string connectionId, SshConnectRequest request)
    {
        var chain = new SshChain(manager, connectionId, request);
        try
        {
            chain.Build();
            return chain;
        }
        catch
        {
            bool rejected = chain.HostKeyRejected;
            chain.Dispose();
            if (rejected)
                throw new HostKeyRejectedException();
            throw;
        }
    }

    private void Build()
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
        ConnectHost = connectHost;
        ConnectPort = connectPort;
        RealHost = target.Host;
        RealPort = target.Port;
        ApplyProxy = targetDirect;
        Client = ConnectClient(target, connectHost, connectPort, target.Host, target.Port, applyProxy: targetDirect);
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

        client.HostKeyReceived += (_, e) =>
        {
            if (!_manager.VerifyHostKey(ConnectionId, realHost, realPort, e))
                HostKeyRejected = true;
        };
        try
        {
            client.Connect();
            return client;
        }
        catch
        {
            try { client.Dispose(); } catch { }
            throw;
        }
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
                        ConnectionId = ConnectionId,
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

    /// <summary>创建独立 SFTP 通道：复用同一目标地址（含跳板转发与代理）、认证方式与主机指纹校验。</summary>
    public SftpClient CreateSftpClient()
    {
        if (!Client.IsConnected)
            throw new InvalidOperationException("SSH 连接尚未就绪");

        ConnectionInfo info = BuildConnectionInfo(Target, ConnectHost, ConnectPort, ApplyProxy);
        var sftp = new SftpClient(info);
        if (Target.KeepAlive && Target.KeepAliveIntervalSec > 0)
            sftp.KeepAliveInterval = TimeSpan.FromSeconds(Math.Clamp(Target.KeepAliveIntervalSec, 5, 3600));
        sftp.HostKeyReceived += (_, e) =>
        {
            if (!_manager.VerifyHostKey(ConnectionId, RealHost, RealPort, e))
                HostKeyRejected = true;
        };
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
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try { Client?.Disconnect(); } catch { }
        try { Client?.Dispose(); } catch { }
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
}

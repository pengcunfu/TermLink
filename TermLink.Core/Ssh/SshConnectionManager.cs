using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using TermLink.Core.KnownHosts;
using TermLink.Core.Sessions;

namespace TermLink.Core.Ssh;

/// <summary>SSH 连接管理器：创建/持有连接，转发数据与状态事件，承接主机指纹与键盘交互确认。</summary>
public sealed class SshConnectionManager : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SshConnection> _connections = new(StringComparer.Ordinal);

    static SshConnectionManager()
    {
        // 注册 GBK / GB18030 / Big5 / Shift_JIS 等代码页，供非 UTF-8 会话输入编码使用
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public SshConnectionManager(KnownHostsStore knownHosts)
    {
        KnownHosts = knownHosts;
    }

    internal KnownHostsStore KnownHosts { get; }

    /// <summary>终端输出（字节流）。</summary>
    public event Action<SshDataEvent>? DataReceived;

    /// <summary>连接状态变化：connecting / connected / disconnected / failed。</summary>
    public event Action<SshStateEvent>? StateChanged;

    /// <summary>主机指纹确认（首次连接或指纹变化）。返回 true 表示信任并继续连接。</summary>
    public Func<HostKeyPromptRequest, Task<bool>>? HostKeyPromptHandler { get; set; }

    /// <summary>键盘交互认证（2FA 等）。返回 null 表示取消。</summary>
    public Func<AuthPromptRequest, Task<string[]?>>? AuthPromptHandler { get; set; }

    public string Connect(SshConnectRequest request)
    {
        string id = IdGen.New("conn");
        var connection = new SshConnection(this, id, request);
        lock (_gate)
            _connections[id] = connection;
        connection.Start();
        return id;
    }

    public bool Write(string connectionId, byte[] data)
    {
        SshConnection? connection = Find(connectionId);
        if (connection is null)
            return false;
        connection.Write(data);
        return true;
    }

    /// <summary>按会话编码把输入文本编码为字节后写入（非 UTF-8 会话由 Core 统一转码）。</summary>
    public bool WriteText(string connectionId, string text, string? encodingName)
    {
        SshConnection? connection = Find(connectionId);
        if (connection is null)
            return false;
        Encoding encoding = ResolveEncoding(encodingName);
        connection.Write(encoding.GetBytes(text));
        return true;
    }

    public static Encoding ResolveEncoding(string? encodingName)
    {
        if (string.IsNullOrWhiteSpace(encodingName))
            return Encoding.UTF8;
        string normalized = encodingName.Trim().ToLowerInvariant();
        if (normalized is "utf-8" or "utf8")
            return Encoding.UTF8;
        try
        {
            return Encoding.GetEncoding(normalized);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }

    public bool Resize(string connectionId, int cols, int rows)
    {
        SshConnection? connection = Find(connectionId);
        if (connection is null)
            return false;
        connection.Resize(cols, rows);
        return true;
    }

    public bool Acknowledge(string connectionId, long bytes)
    {
        SshConnection? connection = Find(connectionId);
        if (connection is null)
            return false;
        connection.Acknowledge(bytes);
        return true;
    }

    public bool Disconnect(string connectionId)
    {
        SshConnection? connection;
        lock (_gate)
        {
            if (!_connections.TryGetValue(connectionId, out connection))
                return false;
            _connections.Remove(connectionId);
        }
        connection.Disconnect();
        connection.Dispose();
        return true;
    }

    public int ActiveCount
    {
        get
        {
            lock (_gate)
                return _connections.Count;
        }
    }

    internal bool HasConnection(string connectionId) => Find(connectionId) is not null;

    /// <summary>为已建立的 SSH 连接创建 SFTP 通道（由 SftpService 调用）。</summary>
    internal SftpClient CreateSftpClient(string connectionId)
    {
        SshConnection? connection = Find(connectionId);
        if (connection is null)
            throw new InvalidOperationException("SSH 连接不存在或已断开");
        return connection.CreateSftpClient();
    }

    private SshConnection? Find(string connectionId)
    {
        lock (_gate)
            return _connections.TryGetValue(connectionId, out SshConnection? c) ? c : null;
    }

    internal void RaiseData(SshDataEvent e) => DataReceived?.Invoke(e);

    internal void RaiseState(SshStateEvent e) => StateChanged?.Invoke(e);

    /// <summary>主机指纹校验：已信任直接放行，否则弹出确认（首次连接 / 指纹变化）。</summary>
    internal bool VerifyHostKey(string connectionId, string realHost, int realPort, HostKeyEventArgs e)
    {
        string fingerprint = KnownHostsStore.ComputeFingerprint(e.HostKey);
        string keyType = string.IsNullOrWhiteSpace(e.HostKeyName) ? "unknown" : e.HostKeyName;
        HostKeyCheckResult check = KnownHosts.Check(realHost, realPort, keyType, fingerprint);

        if (check.Verdict == HostKeyVerdict.Trusted)
        {
            e.CanTrust = true;
            return true;
        }

        bool accept = AskHostKey(new HostKeyPromptRequest
        {
            ConnectionId = connectionId,
            Host = realHost,
            Port = realPort,
            KeyType = keyType,
            Fingerprint = fingerprint,
            Verdict = check.Verdict == HostKeyVerdict.Changed ? "changed" : "unknown",
            ExistingFingerprint = check.Existing?.Fingerprint,
        });

        if (accept)
        {
            KnownHosts.Trust(realHost, realPort, keyType, fingerprint, Convert.ToBase64String(e.HostKey));
            e.CanTrust = true;
            return true;
        }
        e.CanTrust = false;
        return false;
    }

    internal bool AskHostKey(HostKeyPromptRequest request)
    {
        Func<HostKeyPromptRequest, Task<bool>>? handler = HostKeyPromptHandler;
        if (handler is null)
            return false;
        try
        {
            return handler(request).GetAwaiter().GetResult();
        }
        catch
        {
            return false;
        }
    }

    internal string[]? AskAuthPrompt(AuthPromptRequest request)
    {
        Func<AuthPromptRequest, Task<string[]?>>? handler = AuthPromptHandler;
        if (handler is null)
            return null;
        try
        {
            return handler(request).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        List<SshConnection> list;
        lock (_gate)
        {
            list = _connections.Values.ToList();
            _connections.Clear();
        }
        foreach (SshConnection connection in list)
        {
            try
            {
                connection.Disconnect();
                connection.Dispose();
            }
            catch
            {
                // 退出时忽略
            }
        }
    }
}

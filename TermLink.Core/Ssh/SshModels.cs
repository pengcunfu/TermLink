using TermLink.Core.KnownHosts;
using TermLink.Core.Sessions;

namespace TermLink.Core.Ssh;

/// <summary>一次连接（单跳）所需的目标与凭据，密码/私钥内容只在 Core 内存中存在。</summary>
public sealed class SshConnectTarget
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "";
    /// <summary>password | publicKey | keyboardInteractive</summary>
    public string AuthType { get; set; } = "password";
    public string? Password { get; set; }
    public string? PrivateKeyContent { get; set; }
    public string? Passphrase { get; set; }
    public string ProxyType { get; set; } = "none";
    public string? ProxyHost { get; set; }
    public int ProxyPort { get; set; }
    public string? ProxyUsername { get; set; }
    public string? ProxyPassword { get; set; }
    public bool KeepAlive { get; set; } = true;
    public int KeepAliveIntervalSec { get; set; } = 30;
    public int TimeoutSeconds { get; set; } = 15;
}

public sealed class SshConnectRequest
{
    public string SessionId { get; set; } = "";
    public string? SessionName { get; set; }
    public SshConnectTarget Target { get; set; } = new();
    public List<SshConnectTarget> JumpHosts { get; set; } = new();
    public string TerminalType { get; set; } = "xterm-256color";
    public int Cols { get; set; } = 120;
    public int Rows { get; set; } = 40;
    public string StartupCommand { get; set; } = "";
}

public sealed class SshDataEvent
{
    public string ConnectionId { get; init; } = "";
    public byte[] Data { get; init; } = Array.Empty<byte>();
}

public sealed class SshStateEvent
{
    public string ConnectionId { get; init; } = "";
    public string SessionId { get; init; } = "";
    /// <summary>connecting | connected | disconnected | failed</summary>
    public string State { get; init; } = "";
    public string? Message { get; init; }
}

public sealed class HostKeyPromptRequest
{
    public string PromptId { get; init; } = "";
    public string ConnectionId { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string KeyType { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    /// <summary>unknown | changed</summary>
    public string Verdict { get; init; } = "unknown";
    public string? ExistingFingerprint { get; init; }
}

public sealed class AuthPromptItem
{
    public string Prompt { get; init; } = "";
    public bool Echo { get; init; }
}

public sealed class AuthPromptRequest
{
    public string PromptId { get; init; } = "";
    public string ConnectionId { get; init; } = "";
    public string? Instruction { get; init; }
    public List<AuthPromptItem> Prompts { get; init; } = new();
}

/// <summary>把会话配置解析成连接请求：从保险箱取密码/口令，从文件读取私钥。</summary>
public static class SshRequestFactory
{
    public static SshConnectRequest Build(Session session, SessionStore sessions, Vault.VaultService vault)
    {
        var request = new SshConnectRequest
        {
            SessionId = session.Id,
            SessionName = session.Name,
            Target = BuildTarget(session, vault),
            TerminalType = string.IsNullOrWhiteSpace(session.Terminal.Type) ? "xterm-256color" : session.Terminal.Type,
            Cols = session.Terminal.Cols > 0 ? session.Terminal.Cols : 120,
            Rows = session.Terminal.Rows > 0 ? session.Terminal.Rows : 40,
            StartupCommand = session.StartupCommand ?? "",
        };

        foreach (string jumpId in session.JumpHosts ?? new List<string>())
        {
            Session? jump = sessions.Get(jumpId);
            if (jump is null)
                throw new InvalidOperationException($"跳板机会话不存在：{jumpId}");
            SshConnectTarget hop = BuildTarget(jump, vault);
            hop.KeepAlive = jump.KeepAlive?.Enabled ?? true;
            hop.KeepAliveIntervalSec = jump.KeepAlive?.IntervalSec ?? 30;
            request.JumpHosts.Add(hop);
        }
        return request;
    }

    public static SshConnectTarget BuildTarget(Session session, Vault.VaultService vault)
    {
        if (string.IsNullOrWhiteSpace(session.Host))
            throw new InvalidOperationException("会话未填写主机地址");

        var target = new SshConnectTarget
        {
            Host = session.Host.Trim(),
            Port = session.Port is > 0 and <= 65535 ? session.Port : 22,
            Username = string.IsNullOrWhiteSpace(session.Username) ? Environment.UserName : session.Username.Trim(),
            AuthType = session.Auth?.Type ?? "password",
            KeepAlive = session.KeepAlive?.Enabled ?? true,
            KeepAliveIntervalSec = session.KeepAlive?.IntervalSec ?? 30,
        };

        switch (target.AuthType)
        {
            case "publicKey":
                target.PrivateKeyContent = LoadPrivateKey(session.Auth!, vault);
                target.Passphrase = ResolveSecret(session.Auth!.PassphraseRef, vault);
                break;
            case "keyboardInteractive":
                break;
            default:
                target.AuthType = "password";
                target.Password = ResolveSecret(session.Auth?.PasswordRef, vault);
                break;
        }

        ProxyConfig proxy = session.Proxy ?? new ProxyConfig();
        if (!string.IsNullOrWhiteSpace(proxy.Type) && !proxy.Type.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            target.ProxyType = proxy.Type.ToLowerInvariant();
            target.ProxyHost = proxy.Host;
            target.ProxyPort = proxy.Port;
            target.ProxyUsername = ResolveSecret(proxy.UsernameRef, vault);
            target.ProxyPassword = ResolveSecret(proxy.PasswordRef, vault);
        }
        return target;
    }

    private static string? ResolveSecret(string? reference, Vault.VaultService vault)
    {
        string? id = Vault.SecretRef.TryGetId(reference);
        if (id is null)
            return null;
        return vault.GetSecret(id);
    }

    private static string LoadPrivateKey(AuthConfig auth, Vault.VaultService vault)
    {
        if (!string.IsNullOrWhiteSpace(auth.KeyId))
        {
            string? content = vault.GetSecret(auth.KeyId);
            if (string.IsNullOrWhiteSpace(content))
                throw new InvalidOperationException("保险箱中找不到该私钥");
            return content;
        }
        if (!string.IsNullOrWhiteSpace(auth.KeyPath))
        {
            string path = auth.KeyPath.Trim();
            if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                path = path == "~" ? home : Path.Combine(home, path[2..]);
            }
            if (!File.Exists(path))
                throw new InvalidOperationException($"私钥文件不存在：{path}");
            return File.ReadAllText(path);
        }
        throw new InvalidOperationException("未配置私钥文件");
    }
}

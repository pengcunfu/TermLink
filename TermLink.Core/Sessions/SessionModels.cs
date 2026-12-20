namespace TermLink.Core.Sessions;

public static class IdGen
{
    public static string New(string prefix) => prefix + "_" + Guid.NewGuid().ToString("N")[..12];
}

public sealed class Session
{
    public string Id { get; set; } = IdGen.New("sess");
    public string Name { get; set; } = "";
    public string? GroupId { get; set; }
    public string Protocol { get; set; } = "ssh";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "";
    public AuthConfig Auth { get; set; } = new();
    public ProxyConfig Proxy { get; set; } = new();
    public List<string> JumpHosts { get; set; } = new();
    public TerminalOptions Terminal { get; set; } = new();
    public KeepAliveOptions KeepAlive { get; set; } = new();
    public List<ForwardRule> Forwarding { get; set; } = new();
    public string StartupCommand { get; set; } = "";
    public SessionOptions Options { get; set; } = new();
    public string Notes { get; set; } = "";
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class AuthConfig
{
    /// <summary>password | publicKey | keyboardInteractive</summary>
    public string Type { get; set; } = "password";
    public string? PasswordRef { get; set; }
    public string? KeyId { get; set; }
    public string? KeyPath { get; set; }
    public string? PassphraseRef { get; set; }
}

public sealed class ProxyConfig
{
    /// <summary>none | socks4 | socks5 | http</summary>
    public string Type { get; set; } = "none";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 1080;
    public string? UsernameRef { get; set; }
    public string? PasswordRef { get; set; }
}

public sealed class TerminalOptions
{
    public string Type { get; set; } = "xterm-256color";
    public string Encoding { get; set; } = "utf-8";
    public int Cols { get; set; } = 120;
    public int Rows { get; set; } = 40;
}

public sealed class KeepAliveOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalSec { get; set; } = 30;
}

public sealed class ForwardRule
{
    public string Id { get; set; } = IdGen.New("fwd");
    /// <summary>local | remote | dynamic</summary>
    public string Type { get; set; } = "local";
    public string BindHost { get; set; } = "127.0.0.1";
    public int BindPort { get; set; }
    public string TargetHost { get; set; } = "127.0.0.1";
    public int TargetPort { get; set; }
    public bool AutoStart { get; set; } = true;
}

public sealed class SessionOptions
{
    public bool Compression { get; set; } = true;
    public bool LegacyAlgorithms { get; set; }
    public bool AutoReconnect { get; set; }
}

public sealed class SessionGroup
{
    public string Id { get; set; } = IdGen.New("grp");
    public string Name { get; set; } = "";
    public string? ParentId { get; set; }
    public int Order { get; set; }
    public bool Expanded { get; set; } = true;
}

public sealed class SessionsDocument
{
    public int Version { get; set; } = 1;
    public List<SessionGroup> Groups { get; set; } = new();
    public List<Session> Sessions { get; set; } = new();
}

/// <summary>会话保存时附带的明文凭据，仅用于写入保险箱，不落 sessions.json。</summary>
public sealed class SessionSecrets
{
    public string? Password { get; set; }
    public string? Passphrase { get; set; }
    public string? ProxyPassword { get; set; }
    /// <summary>非空时把私钥内容写入保险箱，并把 session.Auth.KeyId 指向该条目。</summary>
    public string? PrivateKeyContent { get; set; }
}

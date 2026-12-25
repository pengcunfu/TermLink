using TermLink.Core.Agent;
using TermLink.Core.KnownHosts;
using TermLink.Core.Monitoring;
using TermLink.Core.Sessions;
using TermLink.Core.Settings;
using TermLink.Core.Sftp;
using TermLink.Core.Ssh;
using TermLink.Core.Vault;
using TermLink.Core.WindowStates;

namespace TermLink.Core.Services;

/// <summary>进程内服务定位器（与 TermDeck / DevEnv 相同风格，无 DI 容器）。</summary>
public static class CoreServices
{
    public static SettingsStore Settings { get; private set; } = null!;
    public static SessionStore Sessions { get; private set; } = null!;
    public static VaultService Vault { get; private set; } = null!;
    public static KnownHostsStore KnownHosts { get; private set; } = null!;
    public static SshConnectionManager Ssh { get; private set; } = null!;
    public static SftpService Sftp { get; private set; } = null!;
    public static WindowStateStore WindowStates { get; private set; } = null!;
    public static AgentTerminalManager Agent { get; private set; } = null!;
    public static ServerMonitorService Monitor { get; private set; } = null!;

    public static void Initialize()
    {
        AppPaths.EnsureDirectories();
        Settings = new SettingsStore();
        Sessions = new SessionStore();
        Vault = new VaultService();
        KnownHosts = new KnownHostsStore();
        Ssh = new SshConnectionManager(KnownHosts);
        Sftp = new SftpService(Ssh);
        WindowStates = new WindowStateStore();
        Agent = new AgentTerminalManager(Ssh, Sessions, Vault, Sftp);
        Monitor = new ServerMonitorService(Ssh, Sessions, Vault);
    }

    public static void Shutdown()
    {
        try { Monitor?.Dispose(); } catch { }
        try { Agent?.Dispose(); } catch { }
        try { Sftp?.Dispose(); } catch { }
        try { Ssh?.Dispose(); } catch { }
    }
}

namespace TermLink.Core.Settings;

public sealed class AppSettings
{
    public string Theme { get; set; } = "dark";
    public string Language { get; set; } = "zh-CN";
    public TerminalSettings Terminal { get; set; } = new();
    public BehaviorSettings Behavior { get; set; } = new();
    public SecuritySettings Security { get; set; } = new();
    public AgentSettings Agent { get; set; } = new();
}

public sealed class TerminalSettings
{
    public double FontSize { get; set; } = 14;
    public string FontFamily { get; set; } = "Cascadia Mono, JetBrains Mono, Consolas, 'Courier New', monospace";
    public int Scrollback { get; set; } = 50000;
    public bool CursorBlink { get; set; } = true;
    public double LineHeight { get; set; } = 1.15;
}

public sealed class BehaviorSettings
{
    public bool CopyOnSelect { get; set; }
    public string RightClickMode { get; set; } = "menu";
    public bool MultiLinePasteConfirm { get; set; } = true;
    public bool AutoReconnect { get; set; }
    public bool LogSessions { get; set; }
}

public sealed class SecuritySettings
{
    /// <summary>空闲自动锁定分钟数，0 表示关闭。</summary>
    public int AutoLockMinutes { get; set; }
    public bool ClearClipboard { get; set; }
    public int ClipboardClearSeconds { get; set; } = 30;
}

public sealed class AgentSettings
{
    /// <summary>Claude Code CLI 路径；留空时自动在 PATH 与常见安装目录中查找 claude。</summary>
    public string ClaudePath { get; set; } = "";
    /// <summary>启动 Claude Code 时附加的命令行参数（可选，如 --model）。</summary>
    public string ExtraArgs { get; set; } = "";
}

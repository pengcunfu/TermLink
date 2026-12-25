namespace TermLink.Core.Agent;

/// <summary>打开一个 Agent 终端（本地 ConPTY 中运行 Claude Code）的结果。</summary>
public sealed class AgentOpenResult
{
    public string ConnectionId { get; set; } = "";
    public string WorkspaceDir { get; set; } = "";
    public string Title { get; set; } = "";
}

public sealed class AgentDataEvent
{
    public string ConnectionId { get; init; } = "";
    public byte[] Data { get; init; } = Array.Empty<byte>();
}

public sealed class AgentStateEvent
{
    public string ConnectionId { get; init; } = "";
    public string SessionId { get; init; } = "";
    /// <summary>connected | disconnected | failed</summary>
    public string State { get; init; } = "";
    public string? Message { get; init; }
}

/// <summary>Agent 通过 termlink-remote 执行的一次远端操作记录（用于命令执行记录视图）。</summary>
public sealed class AgentCommandRecord
{
    public string Id { get; set; } = "";
    public string SessionId { get; set; } = "";
    /// <summary>exec | upload | download</summary>
    public string Action { get; set; } = "exec";
    public long Time { get; set; }
    public long DurationMs { get; set; }
    public string? Command { get; set; }
    public string? LocalPath { get; set; }
    public string? RemotePath { get; set; }
    public int? ExitCode { get; set; }
    /// <summary>请求是否被成功处理（exec 需结合 ExitCode 判断命令是否成功）。</summary>
    public bool Ok { get; set; }
    public string? Stdout { get; set; }
    public string? Stderr { get; set; }
    public string? Error { get; set; }
}

/// <summary>AI 工作目录中的文件/子目录条目。</summary>
public sealed class AgentWorkspaceEntry
{
    public string Name { get; set; } = "";
    /// <summary>相对工作目录的路径，使用 / 分隔；根目录为空字符串。</summary>
    public string Path { get; set; } = "";
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
    public long Modified { get; set; }
}

public sealed class AgentWorkspaceListing
{
    public string WorkspaceDir { get; set; } = "";
    public string Path { get; set; } = "";
    public bool Exists { get; set; }
    public List<AgentWorkspaceEntry> Entries { get; set; } = new();
}

public sealed class AgentWorkspaceFile
{
    public string Path { get; set; } = "";
    public string FullPath { get; set; } = "";
    public long Size { get; set; }
    public long Modified { get; set; }
    public bool Binary { get; set; }
    public bool Truncated { get; set; }
    public string Content { get; set; } = "";
}

public sealed class AgentWorkspaceImage
{
    public string Path { get; set; } = "";
    public string Mime { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    public string Base64 { get; set; } = "";
}

/// <summary>本地辅助脚本 termlink-remote.cmd 发往 TermLink 的请求。</summary>
internal sealed class AgentPipeRequest
{
    public string Token { get; set; } = "";
    /// <summary>exec | upload | download | info</summary>
    public string Action { get; set; } = "";
    public string? Command { get; set; }
    public int TimeoutSec { get; set; }
    public string? LocalPath { get; set; }
    public string? RemotePath { get; set; }
}

internal sealed class AgentPipeResponse
{
    public bool Ok { get; set; }
    public int? ExitCode { get; set; }
    public string? Stdout { get; set; }
    public string? Stderr { get; set; }
    public string? Error { get; set; }

    public static AgentPipeResponse Success(int exitCode, string stdout, string stderr) => new()
    {
        Ok = true,
        ExitCode = exitCode,
        Stdout = stdout,
        Stderr = stderr,
    };

    public static AgentPipeResponse Fail(string error) => new()
    {
        Ok = false,
        Error = error,
    };
}

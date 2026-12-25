using System.Text;
using TermLink.Core.Sessions;

namespace TermLink.Core.Agent;

/// <summary>写入 Agent 工作目录的连接配置：本地辅助脚本据此找到 TermLink 的命名管道与授权令牌。</summary>
public sealed class AgentConnectionConfig
{
    public string PipeName { get; set; } = "";
    public string Token { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string SessionName { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Username { get; set; } = "";
    public string Workspace { get; set; } = "";
}

/// <summary>
/// 每个服务器会话对应一个 Agent 工作目录：生成 CLAUDE.md、本地辅助脚本（termlink-remote.cmd / .ps1）与连接配置。
/// CLAUDE.md 只维护受管区块（termlink:agent:begin/end 之间），用户自己写的内容不会被覆盖。
/// </summary>
public static class AgentWorkspace
{
    public const string ManagedBegin = "<!-- termlink:agent:begin -->";
    public const string ManagedEnd = "<!-- termlink:agent:end -->";
    public const string HelperCommand = "termlink-remote.cmd";

    private const string HelperDirName = ".termlink";
    private const string BinDirName = "bin";

    public static string Prepare(string workspaceDir, Session session, SessionStore sessions, string pipeName, string token)
    {
        string fullDir = Path.GetFullPath(workspaceDir);
        Directory.CreateDirectory(fullDir);

        string metaDir = Path.Combine(fullDir, HelperDirName);
        string binDir = Path.Combine(metaDir, BinDirName);
        Directory.CreateDirectory(binDir);

        AtomicFile.WriteAllText(Path.Combine(binDir, "termlink-remote.ps1"), PowerShellHelperSource);
        AtomicFile.WriteAllText(Path.Combine(binDir, HelperCommand), CmdWrapperSource);

        var config = new AgentConnectionConfig
        {
            PipeName = pipeName,
            Token = token,
            SessionId = session.Id,
            SessionName = session.Name,
            Host = session.Host,
            Port = session.Port,
            Username = EffectiveUsername(session),
            Workspace = fullDir,
        };
        JsonFile.Write(Path.Combine(metaDir, "config.json"), config);

        UpsertManagedBlock(
            Path.Combine(fullDir, "CLAUDE.md"),
            BuildManagedBlock(session, sessions, fullDir));

        EnsureClaudeSettings(fullDir);
        return fullDir;
    }

    /// <summary>生成受管区块内容：目标服务器信息、远程操作方式与安全约定。</summary>
    public static string BuildManagedBlock(Session session, SessionStore sessions, string workspaceDir)
    {
        var sb = new StringBuilder();
        sb.AppendLine(ManagedBegin);
        sb.AppendLine("# 服务器运维 Agent 工作区");
        sb.AppendLine();
        sb.AppendLine("你正在燧岚终端（TermLink）的 AI 运维 Agent 工作区中运行，负责协助用户运维下面这台服务器。");
        sb.AppendLine();
        sb.AppendLine("## 目标服务器");
        sb.AppendLine();
        sb.AppendLine($"- 会话名称：{session.Name}");
        sb.AppendLine($"- 连接地址：{EffectiveUsername(session)}@{session.Host}:{session.Port}");
        sb.AppendLine($"- 工作目录：{workspaceDir}");
        if (session.JumpHosts is { Count: > 0 })
        {
            var hops = new List<string>();
            foreach (string jumpId in session.JumpHosts)
            {
                Session? jump = sessions.Get(jumpId);
                hops.Add(jump is null ? jumpId : $"{jump.Name}（{EffectiveUsername(jump)}@{jump.Host}:{jump.Port}）");
            }
            sb.AppendLine($"- 跳板机链：{string.Join(" → ", hops)}");
        }
        if (!string.IsNullOrWhiteSpace(session.Notes))
        {
            sb.AppendLine();
            sb.AppendLine("### 用户备注");
            sb.AppendLine();
            sb.AppendLine(session.Notes.Trim());
        }
        sb.AppendLine();
        sb.AppendLine("## 远程操作方式");
        sb.AppendLine();
        sb.AppendLine($"使用 `{HelperCommand}` 在远程服务器上执行命令。它已加入本终端的 PATH，直接复用 TermLink 托管的 SSH 连接与凭据（支持密码、私钥、跳板机与代理），**不需要也不应该自行配置 ssh 登录密码或私钥**。");
        sb.AppendLine();
        sb.AppendLine("```bash");
        sb.AppendLine($"{HelperCommand} exec \"uname -a\"");
        sb.AppendLine($"{HelperCommand} exec \"systemctl status nginx\"");
        sb.AppendLine($"{HelperCommand} exec --timeout 300 \"apt-get update\"");
        sb.AppendLine($"{HelperCommand} upload ./local-file.txt /tmp/remote-file.txt");
        sb.AppendLine($"{HelperCommand} download /var/log/syslog ./syslog.log");
        sb.AppendLine($"{HelperCommand} info");
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("- `exec <命令>`：通过远端登录 shell 执行命令，返回标准输出、标准错误与远端退出码；默认超时 60 秒，可用 `--timeout <秒>` 调整。");
        sb.AppendLine("- `exec -`：从标准输入读取待执行命令（适合包含引号或换行的复杂命令）。");
        sb.AppendLine("- `upload <本地文件> <远端路径>` / `download <远端路径> <本地文件>`：通过 SFTP 传输文件；本地路径必须位于本工作目录内。");
        sb.AppendLine("- 加上 `--json` 可输出结构化结果（含 ok / exitCode / stdout / stderr）。");
        sb.AppendLine("- 若命令过长或引号复杂，可在本工作目录写脚本后通过 `exec - < 脚本文件` 传入。");
        sb.AppendLine();
        sb.AppendLine("## 工作约定");
        sb.AppendLine();
        sb.AppendLine("- 本工作目录用于存放该服务器的笔记、排查记录与临时脚本；`CLAUDE.md` 中本区块之外的内容由用户维护，请勿覆盖。不要删除 `.termlink/` 目录。");
        sb.AppendLine("- 先只读排查（查看日志、状态、配置），确认原因后再动手修改。");
        sb.AppendLine("- 涉及删除文件、重启/停止服务、修改系统配置、杀进程、关机重启等破坏性操作前，先向用户说明影响并获得确认。");
        sb.AppendLine("- 不要在命令或文件中输出、保存服务器的密码、私钥等凭据。");
        sb.AppendLine(ManagedEnd);
        return sb.ToString();
    }

    /// <summary>替换 CLAUDE.md 中的受管区块；文件不存在时创建，存在但没有区块时追加到末尾。</summary>
    public static void UpsertManagedBlock(string path, string block)
    {
        string normalizedBlock = block.Replace("\r\n", "\n").TrimEnd('\n');
        if (!File.Exists(path))
        {
            AtomicFile.WriteAllText(path, normalizedBlock + "\n");
            return;
        }

        string existing = File.ReadAllText(path).Replace("\r\n", "\n");
        int begin = existing.IndexOf(ManagedBegin, StringComparison.Ordinal);
        int end = begin >= 0 ? existing.IndexOf(ManagedEnd, begin, StringComparison.Ordinal) : -1;
        string updated;
        if (begin >= 0 && end >= 0)
        {
            int endIndex = end + ManagedEnd.Length;
            updated = existing[..begin] + normalizedBlock + existing[endIndex..];
        }
        else
        {
            string trimmed = existing.TrimEnd('\n');
            updated = trimmed.Length == 0 ? normalizedBlock + "\n" : trimmed + "\n\n" + normalizedBlock + "\n";
        }
        if (!string.Equals(existing, updated, StringComparison.Ordinal))
            AtomicFile.WriteAllText(path, updated);
    }

    private static string EffectiveUsername(Session session) =>
        string.IsNullOrWhiteSpace(session.Username) ? Environment.UserName : session.Username.Trim();

    private static void EnsureClaudeSettings(string workspaceDir)
    {
        string claudeDir = Path.Combine(workspaceDir, ".claude");
        string settingsPath = Path.Combine(claudeDir, "settings.json");
        if (File.Exists(settingsPath))
            return;
        Directory.CreateDirectory(claudeDir);
        AtomicFile.WriteAllText(settingsPath,
            """
            {
              "permissions": {
                "allow": [
                  "Bash(termlink-remote.cmd:*)",
                  "Bash(.termlink/bin/termlink-remote.cmd:*)"
                ]
              }
            }
            """ + "\n");
    }

    internal const string CmdWrapperSource =
        """
        @echo off
        setlocal
        set "PS=powershell"
        where pwsh >nul 2>nul && set "PS=pwsh"
        "%PS%" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0termlink-remote.ps1" %*
        exit /b %ERRORLEVEL%
        """;

    internal const string PowerShellHelperSource =
        """
        # TermLink AI agent helper. Generated by TermLink (termlink-remote.cmd); do not edit.
        # Talks to the running TermLink app over a local named pipe so remote commands reuse
        # TermLink's managed SSH connection and credentials without exposing secrets.
        [CmdletBinding(PositionalBinding = $false)]
        param(
            [Parameter(Position = 0)][string]$Action = "",
            [Parameter(Position = 1, ValueFromRemainingArguments = $true)][string[]]$Rest = @()
        )
        $ErrorActionPreference = 'Stop'
        try {
            [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
            $OutputEncoding = [System.Text.Encoding]::UTF8
        } catch { }

        function Fail([string]$Message) {
            [Console]::Error.WriteLine("termlink-remote: $Message")
            exit 1
        }

        if ([string]::IsNullOrWhiteSpace($Action)) {
            Fail "usage: termlink-remote.cmd exec <command> | upload <local> <remote> | download <remote> <local> | info"
        }

        $configPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'config.json'
        if (-not (Test-Path -LiteralPath $configPath)) {
            Fail "connection config not found: $configPath (open the AI agent from TermLink first)"
        }
        try {
            $cfg = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
        } catch {
            Fail "invalid config: $($_.Exception.Message)"
        }

        $timeout = 60
        $json = $false
        $positional = New-Object System.Collections.Generic.List[string]
        for ($i = 0; $i -lt $Rest.Count; $i++) {
            $a = $Rest[$i]
            if ($a -eq '--json') {
                $json = $true
            } elseif ($a -eq '--timeout') {
                if ($i + 1 -ge $Rest.Count) { Fail "--timeout requires seconds" }
                $i++
                $parsed = 0
                if (-not [int]::TryParse($Rest[$i], [ref]$parsed) -or $parsed -le 0) { Fail "invalid --timeout value" }
                $timeout = $parsed
            } else {
                $positional.Add($a)
            }
        }

        $request = @{ token = [string]$cfg.token; action = $Action }
        if ($Action -eq 'exec') {
            if ($positional.Count -eq 0) { Fail "usage: termlink-remote.cmd exec <command> | -" }
            $command = ""
            if ($positional.Count -eq 1 -and $positional[0] -eq '-') {
                $command = [Console]::In.ReadToEnd()
            } else {
                $command = ($positional -join ' ')
            }
            if ([string]::IsNullOrWhiteSpace($command)) { Fail "empty command" }
            $request.command = $command
            $request.timeoutSec = $timeout
        } elseif ($Action -eq 'upload') {
            if ($positional.Count -ne 2) { Fail "usage: termlink-remote.cmd upload <local> <remote>" }
            $request.localPath = $positional[0]
            $request.remotePath = $positional[1]
        } elseif ($Action -eq 'download') {
            if ($positional.Count -ne 2) { Fail "usage: termlink-remote.cmd download <remote> <local>" }
            $request.remotePath = $positional[0]
            $request.localPath = $positional[1]
        } elseif ($Action -ne 'info') {
            Fail "unknown action '$Action' (exec | upload | download | info)"
        }

        function Read-Exact([System.IO.Stream]$Stream, [int]$Count) {
            $buffer = New-Object byte[] $Count
            $offset = 0
            while ($offset -lt $Count) {
                $n = $Stream.Read($buffer, $offset, $Count - $offset)
                if ($n -le 0) { throw "connection closed" }
                $offset += $n
            }
            return ,$buffer
        }

        $responseText = ""
        $resp = $null
        $pipe = $null
        try {
            $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', [string]$cfg.pipeName, [System.IO.Pipes.PipeDirection]::InOut, [System.IO.Pipes.PipeOptions]::None)
            $pipe.Connect(5000)
            $jsonRequest = $request | ConvertTo-Json -Compress -Depth 6
            $bytes = [System.Text.Encoding]::UTF8.GetBytes($jsonRequest)
            $lenBytes = [BitConverter]::GetBytes([int]$bytes.Length)
            $pipe.Write($lenBytes, 0, 4)
            $pipe.Write($bytes, 0, $bytes.Length)
            $pipe.Flush()

            $lenBuf = Read-Exact $pipe 4
            $respLen = [BitConverter]::ToInt32($lenBuf, 0)
            if ($respLen -le 0 -or $respLen -gt 33554432) { throw "invalid response size" }
            $respBytes = Read-Exact $pipe $respLen
            $responseText = [System.Text.Encoding]::UTF8.GetString($respBytes)
            $resp = $responseText | ConvertFrom-Json
        } catch {
            Fail "cannot talk to TermLink: $($_.Exception.Message)"
        } finally {
            if ($null -ne $pipe) { $pipe.Dispose() }
        }

        if ($json) {
            [Console]::Out.WriteLine($responseText)
        }
        if (-not $resp.ok) {
            if (-not $json) { Fail ([string]$resp.error) }
            exit 1
        }
        switch ($Action) {
            'exec' {
                if (-not $json) {
                    if ($resp.stdout) { [Console]::Out.Write([string]$resp.stdout) }
                    if ($resp.stderr) { [Console]::Error.Write([string]$resp.stderr) }
                }
                $code = 0
                if ($null -ne $resp.exitCode) { $code = [int]$resp.exitCode }
                exit $code
            }
            'info' {
                if (-not $json) { [Console]::Out.WriteLine([string]$resp.stdout) }
                exit 0
            }
            default {
                if (-not $json -and $resp.stdout) { [Console]::Out.WriteLine([string]$resp.stdout) }
                exit 0
            }
        }
        """;
}

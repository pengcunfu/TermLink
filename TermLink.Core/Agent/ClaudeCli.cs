using System.Text;

namespace TermLink.Core.Agent;

/// <summary>要启动的 Claude Code 进程：可执行文件与已拼好的参数。</summary>
public sealed record ClaudeCommand(string Executable, string Arguments);

/// <summary>定位本机 Claude Code CLI（claude.exe / claude.cmd / claude.bat）。</summary>
public static class ClaudeCli
{
    private static readonly string[] CandidateNames = { "claude.exe", "claude.cmd", "claude.bat" };

    /// <summary>定位并构造启动命令；找不到时抛出带中文指引的异常。</summary>
    public static ClaudeCommand Resolve(string? configuredPath, string? extraArgs, string? pathEnv = null, IEnumerable<string>? extraDirectories = null)
    {
        string? path = Find(configuredPath, pathEnv, extraDirectories);
        if (path is null)
        {
            throw new InvalidOperationException(
                "未找到 Claude Code CLI（claude）。请先安装 Claude Code CLI 并确认命令行可运行 claude，或在「设置 → AI Agent」中填写 claude 可执行文件路径。");
        }
        return Build(path, extraArgs);
    }

    public static string? Find(string? configuredPath, string? pathEnv = null, IEnumerable<string>? extraDirectories = null)
    {
        List<string> directories = CollectDirectories(pathEnv, extraDirectories);
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string configured = ExpandPath(configuredPath.Trim().Trim('"'));
            if (configured.Length == 0)
                return null;
            if (Path.IsPathRooted(configured))
                return File.Exists(configured) ? Path.GetFullPath(configured) : null;
            foreach (string dir in directories)
            {
                foreach (string name in ExpandCandidateNames(configured))
                {
                    string? found = TryFile(dir, name);
                    if (found is not null)
                        return found;
                }
            }
            return null;
        }

        foreach (string dir in directories)
        {
            foreach (string name in CandidateNames)
            {
                string? found = TryFile(dir, name);
                if (found is not null)
                    return found;
            }
        }
        return null;
    }

    /// <summary>把解析到的可执行文件转换成可直接交给 CreateProcess 的启动命令（.cmd/.bat 经 cmd.exe 启动）。</summary>
    public static ClaudeCommand Build(string executablePath, string? extraArgs)
    {
        string args = (extraArgs ?? "").Trim();
        string ext = Path.GetExtension(executablePath).ToLowerInvariant();
        if (ext is ".cmd" or ".bat")
        {
            string cmdExe = Environment.GetEnvironmentVariable("ComSpec")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            string inner = "\"" + executablePath + "\"" + (args.Length > 0 ? " " + args : "");
            // cmd /c 的规则：整个命令再包一层引号，配合 /s 让首尾引号被剥掉
            return new ClaudeCommand(cmdExe, "/d /s /c \"" + inner + "\"");
        }
        return new ClaudeCommand(executablePath, args);
    }

    public static string ComposeCommandLine(ClaudeCommand command)
    {
        var builder = new StringBuilder();
        builder.Append('"').Append(command.Executable).Append('"');
        if (!string.IsNullOrWhiteSpace(command.Arguments))
            builder.Append(' ').Append(command.Arguments);
        return builder.ToString();
    }

    private static List<string> CollectDirectories(string? pathEnv, IEnumerable<string>? extraDirectories)
    {
        var directories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            string trimmed = ExpandPath(dir.Trim().Trim('"'));
            if (trimmed.Length == 0)
                return;
            if (seen.Add(trimmed))
                directories.Add(trimmed);
        }

        if (extraDirectories is not null)
        {
            foreach (string dir in extraDirectories)
                Add(dir);
        }

        string path = pathEnv ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
            Add(dir);

        // 常见安装位置兜底
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Path.Combine(appData, "npm"));
        Add(Path.Combine(localAppData, "Programs", "claude"));
        Add(Path.Combine(localAppData, "Microsoft", "WinGet", "Links"));
        Add(Path.Combine(userProfile, ".local", "bin"));
        return directories;
    }

    private static IEnumerable<string> ExpandCandidateNames(string configured)
    {
        yield return configured;
        if (Path.GetExtension(configured).Length == 0)
        {
            yield return configured + ".exe";
            yield return configured + ".cmd";
            yield return configured + ".bat";
        }
    }

    private static string? TryFile(string directory, string fileName)
    {
        try
        {
            string candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        catch
        {
            // PATH 中的非法条目不阻塞定位
        }
        return null;
    }

    private static string ExpandPath(string path)
    {
        try
        {
            return Environment.ExpandEnvironmentVariables(path);
        }
        catch
        {
            return path;
        }
    }
}

namespace TermLink.Core;

/// <summary>
/// 数据目录约定：用户数据在 文档\FNSoftware\TermLink，缓存/日志在 AppData 子目录。
/// 可用环境变量 TERMLINK_DATA_DIR 覆盖；可执行文件同目录存在 portable.flag 时进入便携模式（数据放 exe 同级 data\）。
/// </summary>
public static class AppPaths
{
    private static readonly Lazy<string> UserDataLazy = new(ResolveUserDataDirectory, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string UserDataDirectory => UserDataLazy.Value;

    public static string LocalDataDirectory => Path.Combine(UserDataDirectory, "AppData");

    public static string SettingsFile => Path.Combine(UserDataDirectory, "config.json");

    public static string SessionsFile => Path.Combine(UserDataDirectory, "sessions.json");

    public static string KnownHostsFile => Path.Combine(UserDataDirectory, "known_hosts.json");

    public static string VaultFile => Path.Combine(UserDataDirectory, "vault.dat");

    public static string WindowStateFile => Path.Combine(UserDataDirectory, "window.json");

    public static string KeysDirectory => Path.Combine(UserDataDirectory, "keys");

    public static string AgentsDirectory => Path.Combine(UserDataDirectory, "agents");

    public static string BackupsDirectory => Path.Combine(UserDataDirectory, "backups");

    public static string LogDirectory => Path.Combine(LocalDataDirectory, "logs");

    private static string ResolveUserDataDirectory()
    {
        string? custom = Environment.GetEnvironmentVariable("TERMLINK_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(custom))
            return Path.GetFullPath(custom.Trim());

        string baseDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(baseDir, "portable.flag")))
            return Path.Combine(baseDir, "data");

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "FNSoftware",
            "TermLink");
    }

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(UserDataDirectory);
        Directory.CreateDirectory(LocalDataDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}

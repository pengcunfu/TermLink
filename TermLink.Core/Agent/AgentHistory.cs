using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TermLink.Core.Agent;

/// <summary>
/// Agent 命令执行记录的本地持久化：每个工作目录一个 `.termlink/history.jsonl`，每行一条 JSON。
/// 写入时裁剪超长输出，文件过大时只保留最近 MaxRecords 条。
/// </summary>
public static class AgentHistory
{
    public const int MaxRecords = 500;
    private const int MaxStoredOutputChars = 32_000;
    private const int MaxStoredCommandChars = 8_000;
    private const long TrimThresholdBytes = 8 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly ConcurrentDictionary<string, object> FileLocks = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions LineOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string FilePath(string workspaceDir) => Path.Combine(workspaceDir, ".termlink", "history.jsonl");

    public static AgentCommandRecord Append(string workspaceDir, AgentCommandRecord record)
    {
        string path = Path.GetFullPath(FilePath(workspaceDir));
        record.Command = Clip(record.Command, MaxStoredCommandChars);
        record.Stdout = Clip(record.Stdout, MaxStoredOutputChars);
        record.Stderr = Clip(record.Stderr, MaxStoredOutputChars);
        record.Error = Clip(record.Error, MaxStoredCommandChars);
        string line = JsonSerializer.Serialize(record, LineOptions);
        lock (GetLock(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, line + "\n", Utf8NoBom);
            TrimIfNeeded(path);
        }
        return record;
    }

    /// <summary>读取最近记录，按时间倒序（最新在前）。</summary>
    public static List<AgentCommandRecord> Read(string workspaceDir, int limit = 200)
    {
        string path = Path.GetFullPath(FilePath(workspaceDir));
        int max = Math.Clamp(limit <= 0 ? 200 : limit, 1, MaxRecords);
        lock (GetLock(path))
        {
            if (!File.Exists(path))
                return new List<AgentCommandRecord>();
            string[] lines;
            try
            {
                lines = File.ReadAllLines(path, Utf8NoBom);
            }
            catch (IOException)
            {
                return new List<AgentCommandRecord>();
            }
            var records = new List<AgentCommandRecord>(Math.Min(max, lines.Length));
            for (int i = lines.Length - 1; i >= 0 && records.Count < max; i--)
            {
                string line = lines[i].Trim();
                if (line.Length == 0)
                    continue;
                try
                {
                    AgentCommandRecord? record = JsonSerializer.Deserialize<AgentCommandRecord>(line, LineOptions);
                    if (record is not null)
                        records.Add(record);
                }
                catch (JsonException)
                {
                    // 跳过损坏行
                }
            }
            return records;
        }
    }

    public static void Clear(string workspaceDir)
    {
        string path = Path.GetFullPath(FilePath(workspaceDir));
        lock (GetLock(path))
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException)
            {
                // 清理失败忽略
            }
        }
    }

    private static void TrimIfNeeded(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length <= TrimThresholdBytes)
                return;
            string[] lines = File.ReadAllLines(path, Utf8NoBom)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToArray();
            if (lines.Length <= MaxRecords)
                return;
            string kept = string.Join("\n", lines[^MaxRecords..]) + "\n";
            AtomicFile.WriteAllText(path, kept);
        }
        catch (IOException)
        {
            // 裁剪失败不影响本次写入
        }
    }

    private static object GetLock(string fullPath) => FileLocks.GetOrAdd(fullPath, _ => new object());

    private static string? Clip(string? value, int max)
    {
        if (value is null || value.Length <= max)
            return value;
        return value[..max] + $"\n...[记录已截断，完整长度 {value.Length} 字符]";
    }
}

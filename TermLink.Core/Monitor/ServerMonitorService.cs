using System.Globalization;
using TermLink.Core.Agent;
using TermLink.Core.Sessions;
using TermLink.Core.Ssh;
using TermLink.Core.Vault;

namespace TermLink.Core.Monitoring;

/// <summary>
/// 服务器状态采集：复用会话配置与凭据，通过单次远端 shell 脚本读取 Linux 的负载、CPU、内存、磁盘、网络与进程信息。
/// 每个会话复用一条独立 SSH 连接，网络速率由相邻两次采集的累计字节差计算。
/// </summary>
public sealed class ServerMonitorService : IDisposable
{
    private sealed class Entry
    {
        public required AgentRemoteSession Executor { get; init; }
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public long LastNetTime;
        public long LastRx;
        public long LastTx;
        public bool HasNetSample;
    }

    private readonly SshConnectionManager _ssh;
    private readonly SessionStore _sessions;
    private readonly VaultService _vault;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private bool _disposed;

    public ServerMonitorService(SshConnectionManager ssh, SessionStore sessions, VaultService vault)
    {
        _ssh = ssh;
        _sessions = sessions;
        _vault = vault;
    }

    public async Task<ServerMetrics> CollectAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new ArgumentException("缺少 sessionId");
        if (_sessions.Get(sessionId) is null)
            throw new InvalidOperationException("会话不存在");
        if (_disposed)
            throw new ObjectDisposedException(nameof(ServerMonitorService));

        Entry entry = GetOrCreate(sessionId);
        await entry.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            AgentPipeResponse response = await entry.Executor.ExecuteAsync(MonitorScript, 15).ConfigureAwait(false);
            if (!response.Ok)
                throw new InvalidOperationException(response.Error ?? "无法采集服务器状态");
            string stdout = response.Stdout ?? "";
            if (stdout.Trim().Length == 0)
                throw new InvalidOperationException("远端未返回监控数据，请确认服务器为 Linux 系统");

            ServerMetrics metrics = ServerMetricsParser.Parse(stdout);
            if (string.IsNullOrWhiteSpace(metrics.HostName)
                && string.IsNullOrWhiteSpace(metrics.Os)
                && metrics.MemTotalBytes == 0
                && metrics.CpuCores == 0)
            {
                throw new InvalidOperationException("远端未返回监控数据，请确认服务器为 Linux 系统");
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            metrics.CollectedAt = now;
            if (entry.HasNetSample && now > entry.LastNetTime)
            {
                double seconds = (now - entry.LastNetTime) / 1000.0;
                metrics.NetRxBps = Math.Max(0, (metrics.NetRxBytes - entry.LastRx) / seconds);
                metrics.NetTxBps = Math.Max(0, (metrics.NetTxBytes - entry.LastTx) / seconds);
            }
            entry.HasNetSample = true;
            entry.LastNetTime = now;
            entry.LastRx = metrics.NetRxBytes;
            entry.LastTx = metrics.NetTxBytes;
            return metrics;
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    /// <summary>会话删除或不再需要时释放其监控连接。</summary>
    public void Close(string sessionId)
    {
        Entry? entry;
        lock (_gate)
            _entries.Remove(sessionId, out entry);
        if (entry is null)
            return;
        try { entry.Executor.Dispose(); } catch { }
    }

    private Entry GetOrCreate(string sessionId)
    {
        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ServerMonitorService));
            if (_entries.TryGetValue(sessionId, out Entry? existing))
                return existing;
            var entry = new Entry
            {
                Executor = new AgentRemoteSession(_ssh, _sessions, _vault, "monitor_" + sessionId, sessionId),
            };
            _entries[sessionId] = entry;
            return entry;
        }
    }

    public void Dispose()
    {
        List<Entry> entries;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            entries = _entries.Values.ToList();
            _entries.Clear();
        }
        foreach (Entry entry in entries)
        {
            try { entry.Executor.Dispose(); } catch { }
        }
    }

    internal const string MonitorScript =
        """
        echo "#host"
        hostname 2>/dev/null || cat /etc/hostname 2>/dev/null
        echo "#os"
        ( . /etc/os-release 2>/dev/null && printf '%s\n' "${PRETTY_NAME:-Linux}" ) || uname -s
        echo "#kernel"
        uname -r 2>/dev/null
        echo "#cores"
        nproc 2>/dev/null || grep -c '^processor' /proc/cpuinfo 2>/dev/null
        echo "#uptime"
        awk '{print $1}' /proc/uptime 2>/dev/null
        echo "#load"
        awk '{print $1" "$2" "$3}' /proc/loadavg 2>/dev/null
        echo "#cpu"
        awk '/^cpu /{s=""; for(i=2;i<=11;i++) s=s (i>2?" ":"") ($i+0); print s}' /proc/stat
        sleep 0.25
        awk '/^cpu /{s=""; for(i=2;i<=11;i++) s=s (i>2?" ":"") ($i+0); print s}' /proc/stat
        echo "#mem"
        grep -E '^(MemTotal|MemAvailable|MemFree|Buffers|Cached|SwapTotal|SwapFree):' /proc/meminfo 2>/dev/null
        echo "#disk"
        df -P -k 2>/dev/null | awk 'NR>1 && $6 ~ /^\// && $1 !~ /^(tmpfs|devtmpfs|overlay|none|udev)/ {print $1"|"$2"|"$3"|"$6}'
        echo "#net"
        awk -F'[: ]+' 'NR>2 && $2 != "lo" {rx+=$3; tx+=$11} END {print rx"|"tx}' /proc/net/dev 2>/dev/null
        echo "#procs"
        ls /proc 2>/dev/null | grep -c '^[0-9]'
        echo "#ps"
        ps -eo pid=,user=,pcpu=,pmem=,rss=,comm=,args= 2>/dev/null | awk '{pid=$1; user=$2; cpu=$3; mem=$4; rss=$5; comm=$6; $1=$2=$3=$4=$5=$6=""; sub(/^ +/,""); args=$0; if (length(args)>200) args=substr(args,1,200); print pid"|"user"|"cpu"|"mem"|"rss"|"comm"|"args}' | sort -t'|' -k3,3 -rn | head -n 8
        """;
}

/// <summary>解析监控脚本的分段输出；格式固定为 #section 头加每行一条数据。</summary>
internal static class ServerMetricsParser
{
    public static ServerMetrics Parse(string output)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string current = "";
        foreach (string rawLine in output.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('#'))
            {
                current = line[1..].Trim().ToLowerInvariant();
                if (!sections.ContainsKey(current))
                    sections[current] = new List<string>();
                continue;
            }
            if (!sections.TryGetValue(current, out List<string>? list))
            {
                list = new List<string>();
                sections[current] = list;
            }
            list.Add(line);
        }

        List<string> Section(string name) =>
            sections.TryGetValue(name, out List<string>? list) ? list : new List<string>();
        string First(string name) => Section(name).FirstOrDefault() ?? "";

        var metrics = new ServerMetrics
        {
            HostName = First("host"),
            Os = First("os"),
            Kernel = First("kernel"),
            CpuCores = (int)ParseDouble(First("cores")),
            UptimeSeconds = ParseDouble(First("uptime")),
        };

        string[] load = First("load").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (load.Length >= 3)
        {
            metrics.Load1 = ParseDouble(load[0]);
            metrics.Load5 = ParseDouble(load[1]);
            metrics.Load15 = ParseDouble(load[2]);
        }

        List<string> cpuLines = Section("cpu");
        if (cpuLines.Count >= 2)
        {
            double[] first = ParseNumbers(cpuLines[0]);
            double[] second = ParseNumbers(cpuLines[1]);
            double busyDelta = Busy(second) - Busy(first);
            double idleDelta = Idle(second) - Idle(first);
            double total = busyDelta + idleDelta;
            if (total > 0)
                metrics.CpuUsagePercent = Math.Clamp(busyDelta / total * 100.0, 0, 100);
        }

        var mem = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string line in Section("mem"))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0)
                continue;
            string key = line[..colon].Trim();
            string valuePart = line[(colon + 1)..].Trim();
            string firstToken = valuePart.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            mem[key] = ParseDouble(firstToken) * 1024;
        }
        metrics.MemTotalBytes = (long)mem.GetValueOrDefault("MemTotal");
        long available = mem.TryGetValue("MemAvailable", out double avail)
            ? (long)avail
            : (long)(mem.GetValueOrDefault("MemFree") + mem.GetValueOrDefault("Buffers") + mem.GetValueOrDefault("Cached"));
        metrics.MemAvailableBytes = Math.Clamp(available, 0, Math.Max(0, metrics.MemTotalBytes));
        metrics.MemUsedBytes = Math.Max(0, metrics.MemTotalBytes - metrics.MemAvailableBytes);
        metrics.SwapTotalBytes = (long)mem.GetValueOrDefault("SwapTotal");
        metrics.SwapUsedBytes = Math.Max(0, metrics.SwapTotalBytes - (long)mem.GetValueOrDefault("SwapFree"));

        foreach (string line in Section("disk"))
        {
            string[] parts = line.Split('|');
            if (parts.Length < 4)
                continue;
            long totalBytes = (long)ParseDouble(parts[1]) * 1024;
            long usedBytes = (long)ParseDouble(parts[2]) * 1024;
            metrics.Disks.Add(new DiskUsage
            {
                FileSystem = parts[0],
                MountPoint = parts[3],
                TotalBytes = totalBytes,
                UsedBytes = usedBytes,
                UsagePercent = totalBytes > 0 ? Math.Clamp(usedBytes / (double)totalBytes * 100.0, 0, 100) : 0,
            });
        }

        string[] net = First("net").Split('|');
        if (net.Length >= 2)
        {
            metrics.NetRxBytes = (long)ParseDouble(net[0]);
            metrics.NetTxBytes = (long)ParseDouble(net[1]);
        }

        metrics.ProcessCount = (int)ParseDouble(First("procs"));

        foreach (string line in Section("ps"))
        {
            string[] parts = line.Split('|', 7);
            if (parts.Length < 7)
                continue;
            metrics.Processes.Add(new ProcessInfo
            {
                Pid = (int)ParseDouble(parts[0]),
                User = parts[1],
                CpuPercent = ParseDouble(parts[2]),
                MemPercent = ParseDouble(parts[3]),
                RssBytes = (long)ParseDouble(parts[4]) * 1024,
                Command = parts[5],
                Args = parts[6],
            });
        }
        return metrics;
    }

    private static double Busy(double[] v) =>
        v[0] + v[1] + v[2] + (v.Length > 5 ? v[5] : 0) + (v.Length > 6 ? v[6] : 0) + (v.Length > 7 ? v[7] : 0);

    private static double Idle(double[] v) =>
        (v.Length > 3 ? v[3] : 0) + (v.Length > 4 ? v[4] : 0);

    private static double[] ParseNumbers(string text)
    {
        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var values = new double[10];
        for (int i = 0; i < tokens.Length && i < values.Length; i++)
            values[i] = ParseDouble(tokens[i]);
        return values;
    }

    private static double ParseDouble(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
    }
}

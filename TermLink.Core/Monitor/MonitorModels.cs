namespace TermLink.Core.Monitoring;

public sealed class ServerMetrics
{
    public string HostName { get; set; } = "";
    public string Os { get; set; } = "";
    public string Kernel { get; set; } = "";
    public int CpuCores { get; set; }
    public double UptimeSeconds { get; set; }
    public double Load1 { get; set; }
    public double Load5 { get; set; }
    public double Load15 { get; set; }
    public double CpuUsagePercent { get; set; }
    public long MemTotalBytes { get; set; }
    public long MemAvailableBytes { get; set; }
    public long MemUsedBytes { get; set; }
    public long SwapTotalBytes { get; set; }
    public long SwapUsedBytes { get; set; }
    public List<DiskUsage> Disks { get; set; } = new();
    public long NetRxBytes { get; set; }
    public long NetTxBytes { get; set; }
    public double NetRxBps { get; set; }
    public double NetTxBps { get; set; }
    public int ProcessCount { get; set; }
    public List<ProcessInfo> Processes { get; set; } = new();
    public long CollectedAt { get; set; }
}

public sealed class DiskUsage
{
    public string FileSystem { get; set; } = "";
    public string MountPoint { get; set; } = "";
    public long TotalBytes { get; set; }
    public long UsedBytes { get; set; }
    public double UsagePercent { get; set; }
}

public sealed class ProcessInfo
{
    public int Pid { get; set; }
    public string User { get; set; } = "";
    public double CpuPercent { get; set; }
    public double MemPercent { get; set; }
    public long RssBytes { get; set; }
    public string Command { get; set; } = "";
    public string Args { get; set; } = "";
}

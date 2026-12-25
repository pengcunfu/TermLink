using TermLink.Core.Monitoring;

namespace TermLink.Tests;

public class MonitorTests
{
    [Fact]
    public void Parser_ParsesMetricsSections()
    {
        const string output = """
#host
prod-web-01
#os
Ubuntu 22.04.4 LTS
#kernel
5.15.0-101-generic
#cores
4
#uptime
234567.89
#load
0.12 0.34 0.56
#cpu
100 0 50 850 0 0 0 0 0 0
150 0 50 900 0 0 0 0 0 0
#mem
MemTotal:       16384000 kB
MemAvailable:    4096000 kB
MemFree:         1024000 kB
Buffers:          256000 kB
Cached:          2048000 kB
SwapTotal:       2097152 kB
SwapFree:        1048576 kB
#disk
/dev/sda1|102400000|51200000|/
#net
1000000|2000000
#procs
128
#ps
1234|root|12.5|3.2|123456|nginx|nginx: worker process
5678|www-data|1.5|0.8|23456|php-fpm|php-fpm: pool www
""";
        ServerMetrics m = ServerMetricsParser.Parse(output);
        Assert.Equal("prod-web-01", m.HostName);
        Assert.Equal("Ubuntu 22.04.4 LTS", m.Os);
        Assert.Equal("5.15.0-101-generic", m.Kernel);
        Assert.Equal(4, m.CpuCores);
        Assert.Equal(234567.89, m.UptimeSeconds, 2);
        Assert.Equal(0.12, m.Load1, 3);
        Assert.Equal(0.34, m.Load5, 3);
        Assert.Equal(0.56, m.Load15, 3);
        Assert.Equal(50.0, m.CpuUsagePercent, 2);
        Assert.Equal(16384000L * 1024, m.MemTotalBytes);
        Assert.Equal(4096000L * 1024, m.MemAvailableBytes);
        Assert.Equal((16384000L - 4096000L) * 1024, m.MemUsedBytes);
        Assert.Equal(2097152L * 1024, m.SwapTotalBytes);
        Assert.Equal(1048576L * 1024, m.SwapUsedBytes);
        Assert.Single(m.Disks);
        Assert.Equal("/dev/sda1", m.Disks[0].FileSystem);
        Assert.Equal("/", m.Disks[0].MountPoint);
        Assert.Equal(50.0, m.Disks[0].UsagePercent, 2);
        Assert.Equal(1000000, m.NetRxBytes);
        Assert.Equal(2000000, m.NetTxBytes);
        Assert.Equal(128, m.ProcessCount);
        Assert.Equal(2, m.Processes.Count);
        Assert.Equal(1234, m.Processes[0].Pid);
        Assert.Equal("root", m.Processes[0].User);
        Assert.Equal(12.5, m.Processes[0].CpuPercent, 2);
        Assert.Equal(123456L * 1024, m.Processes[0].RssBytes);
        Assert.Equal("nginx", m.Processes[0].Command);
        Assert.Equal("nginx: worker process", m.Processes[0].Args);
    }

    [Fact]
    public void Parser_HandlesMissingSectionsAndFallbackMemory()
    {
        ServerMetrics m = ServerMetricsParser.Parse("""
#mem
MemTotal: 1000 kB
MemFree: 200 kB
Buffers: 100 kB
Cached: 300 kB
SwapTotal: 0 kB
SwapFree: 0 kB
#ps
1|root|0.0|0.1|100|init|/sbin/init
""");
        Assert.Equal(0, m.CpuCores);
        Assert.Equal(0, m.CpuUsagePercent);
        Assert.Equal(1000 * 1024, m.MemTotalBytes);
        Assert.Equal(600 * 1024, m.MemAvailableBytes);
        Assert.Equal(400 * 1024, m.MemUsedBytes);
        Assert.Empty(m.Disks);
        Assert.Single(m.Processes);
    }
}

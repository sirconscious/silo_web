namespace Silo.Api.Models;

// What GET /api/stats and GET /api/containers/{id}/stats return: live usage
// read from the cgroups and /proc, not the configured limits. Rates (CPU %,
// bytes per second) are computed from the previous sample.

/// <summary>The whole machine.</summary>
public class HostStats
{
    public int CpuCount { get; set; }
    /// <summary>All CPUs together, 0-100.</summary>
    public double CpuPercent { get; set; }
    public long MemoryTotalBytes { get; set; }
    public long MemoryUsedBytes { get; set; }
    public double[] LoadAverage { get; set; } = [];
}

/// <summary>One container's usage.</summary>
public class ContainerStats
{
    public string Id { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Status { get; set; } = "";
    /// <summary>Percent of one CPU core (200 = two full cores), like top.</summary>
    public double CpuPercent { get; set; }
    /// <summary>The configured limit, in the same unit as CpuPercent.</summary>
    public int CpuLimitPercent { get; set; }
    public long CpuThrottledCount { get; set; }
    public long MemoryBytes { get; set; }
    /// <summary>null: no limit.</summary>
    public long? MemoryLimitBytes { get; set; }
    public long MemoryPeakBytes { get; set; }
    /// <summary>Process memory (heap, stack).</summary>
    public long MemoryAnonBytes { get; set; }
    /// <summary>Page cache (files read or written).</summary>
    public long MemoryFileBytes { get; set; }
    public long MemoryKernelBytes { get; set; }
    public long OomKills { get; set; }
    public int Pids { get; set; }
    public int? PidsLimit { get; set; }
    public long NetRxBytes { get; set; }
    public long NetTxBytes { get; set; }
    public double NetRxBytesPerSec { get; set; }
    public double NetTxBytesPerSec { get; set; }
}

/// <summary>One process of a container.</summary>
public class ProcessStats
{
    /// <summary>PID on the host.</summary>
    public int Pid { get; set; }
    /// <summary>PID inside the container (null for the host-side helper).</summary>
    public int? ContainerPid { get; set; }
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>R running, S sleeping, D disk wait, Z zombie...</summary>
    public string State { get; set; } = "";
    public double CpuPercent { get; set; }
    public long MemoryBytes { get; set; }
    public int Threads { get; set; }
}

public class StatsSnapshot
{
    public DateTime Time { get; set; }
    public HostStats Host { get; set; } = new();
    public List<ContainerStats> Containers { get; set; } = [];
}

public class ContainerStatsDetail
{
    public DateTime Time { get; set; }
    public ContainerStats Container { get; set; } = new();
    public List<ProcessStats> Processes { get; set; } = [];
}

using System.Collections.Concurrent;
using System.Diagnostics;
using Silo.Api.Models;

namespace Silo.Api.Services;

/// <summary>
/// Live resource usage, read from the files the kernel keeps up to date:
/// the container's cgroup (/sys/fs/cgroup/silo/&lt;id&gt;), the host end of its
/// network cable (/sys/class/net/veth&lt;id&gt;) and /proc. Only reads, never
/// changes anything, so no script and no lock are needed.
///
/// CPU % and network speed are differences between two samples, so the
/// previous sample of each container and process is kept in memory.
/// </summary>
public class StatsService(ContainerService containers)
{
    private const string CgroupRoot = "/sys/fs/cgroup/silo";
    private static readonly long ClockTicks = 100; // USER_HZ, 100 on Linux x86/arm
    private static readonly long PageSize = Environment.SystemPageSize;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ConcurrentDictionary<string, Sample> _previous = new();
    private readonly object _hostLock = new();
    private (double Time, long Busy, long Total)? _hostPrevious;
    private double _hostCpu;

    private record Sample(double Time, long Value, double Rate);

    /// <summary>The host and the containers of one group (groupId null: every container).</summary>
    public async Task<StatsSnapshot> GetAllAsync(long? groupId = null)
    {
        List<ContainerRecord> records = await containers.ListAsync(groupId); // also syncs statuses
        Prune();
        return new StatsSnapshot
        {
            Time = DateTime.UtcNow,
            Host = ReadHost(),
            Containers = records.Select(ReadContainer).ToList(),
        };
    }

    public async Task<ContainerStatsDetail> GetOneAsync(string id)
    {
        ContainerRecord record = await containers.GetAsync(id); // 404 if unknown
        return new ContainerStatsDetail
        {
            Time = DateTime.UtcNow,
            Container = ReadContainer(record),
            Processes = record.Status == ContainerStatus.Running ? ReadProcesses(id) : [],
        };
    }

    private ContainerStats ReadContainer(ContainerRecord r)
    {
        var s = new ContainerStats
        {
            Id = r.Id,
            Hostname = r.Hostname,
            Status = r.Status,
            CpuLimitPercent = r.CpuPercent,
        };
        string cg = Path.Combine(CgroupRoot, r.Id);
        if (r.Status != ContainerStatus.Running || !Directory.Exists(cg))
        {
            return s; // nothing runs: all zero
        }

        Dictionary<string, long> cpu = ReadKeyValues(Path.Combine(cg, "cpu.stat"));
        s.CpuPercent = Math.Round(Rate($"cpu:{r.Id}", cpu.GetValueOrDefault("usage_usec")) / 1_000_000 * 100, 1);
        s.CpuThrottledCount = cpu.GetValueOrDefault("nr_throttled");

        s.MemoryBytes = ReadLong(Path.Combine(cg, "memory.current"));
        s.MemoryLimitBytes = ReadLimit(Path.Combine(cg, "memory.max"));
        s.MemoryPeakBytes = ReadLong(Path.Combine(cg, "memory.peak"));
        Dictionary<string, long> mem = ReadKeyValues(Path.Combine(cg, "memory.stat"));
        s.MemoryAnonBytes = mem.GetValueOrDefault("anon");
        s.MemoryFileBytes = mem.GetValueOrDefault("file");
        s.MemoryKernelBytes = mem.GetValueOrDefault("kernel");
        s.OomKills = ReadKeyValues(Path.Combine(cg, "memory.events")).GetValueOrDefault("oom_kill");

        s.Pids = (int)ReadLong(Path.Combine(cg, "pids.current"));
        s.PidsLimit = (int?)ReadLimit(Path.Combine(cg, "pids.max"));

        // The host end of the cable (net-add.sh: veth + first 8 characters of
        // the ID). What the host receives, the container sent, and back.
        string net = $"/sys/class/net/veth{r.Id[..8]}/statistics";
        s.NetTxBytes = ReadLong(Path.Combine(net, "rx_bytes"));
        s.NetRxBytes = ReadLong(Path.Combine(net, "tx_bytes"));
        s.NetRxBytesPerSec = Rate($"rx:{r.Id}", s.NetRxBytes);
        s.NetTxBytesPerSec = Rate($"tx:{r.Id}", s.NetTxBytes);
        return s;
    }

    private List<ProcessStats> ReadProcesses(string id)
    {
        var list = new List<ProcessStats>();
        string procs = Path.Combine(CgroupRoot, id, "cgroup.procs");
        if (!File.Exists(procs))
        {
            return list;
        }
        foreach (string line in SafeReadLines(procs))
        {
            if (!int.TryParse(line, out int pid)) continue;
            try
            {
                // /proc/<pid>/stat: "pid (name) state ppid ...". The name can
                // contain spaces and parentheses, so split after the last ")".
                string stat = File.ReadAllText($"/proc/{pid}/stat");
                int open = stat.IndexOf('(');
                int close = stat.LastIndexOf(')');
                string name = stat[(open + 1)..close];
                string[] f = stat[(close + 2)..].Split(' ');
                // f[0] = field 3 (state); utime 14, stime 15, threads 20, rss 24.
                long ticks = long.Parse(f[11]) + long.Parse(f[12]);
                string cmd = File.ReadAllText($"/proc/{pid}/cmdline").Replace('\0', ' ').Trim();
                list.Add(new ProcessStats
                {
                    Pid = pid,
                    ContainerPid = ReadContainerPid(pid),
                    Name = name,
                    Command = cmd == "" ? $"[{name}]" : cmd,
                    State = f[0],
                    CpuPercent = Math.Round(Rate($"proc:{pid}", ticks) / ClockTicks * 100, 1),
                    MemoryBytes = long.Parse(f[21]) * PageSize,
                    Threads = int.Parse(f[17]),
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentOutOfRangeException)
            {
                // the process exited while being read
            }
        }
        return list.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.MemoryBytes).ToList();
    }

    // "NSpid: <host pid> <container pid>". One number: not in the container's PID namespace.
    private static int? ReadContainerPid(int pid)
    {
        foreach (string line in SafeReadLines($"/proc/{pid}/status"))
        {
            if (!line.StartsWith("NSpid:")) continue;
            string[] parts = line[6..].Split((char[])['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 1 ? int.Parse(parts[^1]) : null;
        }
        return null;
    }

    private HostStats ReadHost()
    {
        Dictionary<string, long> mem = ReadKeyValues("/proc/meminfo"); // in kB
        var host = new HostStats
        {
            CpuCount = Environment.ProcessorCount,
            MemoryTotalBytes = mem.GetValueOrDefault("MemTotal:") * 1024,
            MemoryUsedBytes = (mem.GetValueOrDefault("MemTotal:") - mem.GetValueOrDefault("MemAvailable:")) * 1024,
            LoadAverage = File.ReadAllText("/proc/loadavg").Split(' ').Take(3)
                .Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray(),
        };

        // First line of /proc/stat: "cpu user nice system idle iowait irq softirq steal ...", in ticks.
        long[] t = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1).Take(8).Select(long.Parse).ToArray();
        long idle = t[3] + t[4];
        long total = t.Sum();
        double now = _clock.Elapsed.TotalSeconds;
        lock (_hostLock)
        {
            if (_hostPrevious is { } p && now - p.Time >= 0.2 && total > p.Total)
            {
                _hostCpu = 100.0 * ((total - idle) - p.Busy) / (total - p.Total);
                _hostPrevious = (now, total - idle, total);
            }
            else if (_hostPrevious == null)
            {
                _hostPrevious = (now, total - idle, total);
            }
            host.CpuPercent = Math.Round(_hostCpu, 1);
        }
        return host;
    }

    // Change of a counter per second since the previous sample. Samples
    // closer than 0.2 s keep the last rate (several browsers polling).
    private double Rate(string key, long value)
    {
        double now = _clock.Elapsed.TotalSeconds;
        Sample next = _previous.AddOrUpdate(key,
            _ => new Sample(now, value, 0),
            (_, prev) =>
            {
                double dt = now - prev.Time;
                if (dt < 0.2) return prev;
                // A counter that went down was reset (container restarted).
                double rate = value >= prev.Value ? (value - prev.Value) / dt : 0;
                return new Sample(now, value, rate);
            });
        return Math.Round(next.Rate, 2);
    }

    // Forgets samples of containers and processes that are gone.
    private void Prune()
    {
        double now = _clock.Elapsed.TotalSeconds;
        foreach ((string key, Sample s) in _previous)
        {
            if (now - s.Time > 60) _previous.TryRemove(key, out _);
        }
    }

    private static long ReadLong(string path)
    {
        try
        {
            return long.Parse(File.ReadAllText(path).Trim());
        }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    // "max" means no limit.
    private static long? ReadLimit(string path)
    {
        try
        {
            string v = File.ReadAllText(path).Trim();
            return v == "max" ? null : long.Parse(v);
        }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // "key value" lines (cpu.stat, memory.stat, memory.events, meminfo).
    private static Dictionary<string, long> ReadKeyValues(string path)
    {
        var d = new Dictionary<string, long>();
        foreach (string line in SafeReadLines(path))
        {
            string[] p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2 && long.TryParse(p[1], out long v)) d[p[0]] = v;
        }
        return d;
    }

    private static IEnumerable<string> SafeReadLines(string path)
    {
        try
        {
            return File.ReadAllLines(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

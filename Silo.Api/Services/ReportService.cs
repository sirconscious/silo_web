using Silo.Api.Models;

namespace Silo.Api.Services;

/// <summary>
/// Gathers everything the PDF report shows (settings, live usage, processes,
/// packages, recent events) and renders it with <see cref="ReportDocument"/>.
/// </summary>
public class ReportService(
    ContainerService containers, StatsService stats, PackageService packages, ILogger<ReportService> logger)
{
    private const int EventsPerContainer = 25;
    private const int TopProcesses = 15;

    /// <summary>
    /// The report of one container (id), or of every container of a group
    /// (groupId), or of every container (both null: site admins).
    /// </summary>
    public async Task<byte[]> BuildAsync(long? groupId, string? id, CancellationToken token, string? title = null)
    {
        List<ContainerRecord> records = id == null
            ? await containers.ListAsync(groupId)
            : [await containers.GetAsync(id)]; // 404 if unknown
        long? scope = id == null ? groupId : records[0].GroupId;

        // CPU is a rate: read the counters twice, one second apart.
        await SampleAsync(records, scope);
        await Task.Delay(TimeSpan.FromSeconds(1), token);
        StatsSnapshot snapshot = await stats.GetAllAsync(scope);

        var report = new Report
        {
            Time = snapshot.Time,
            Host = snapshot.Host,
            Single = id != null,
            Title = title,
            Root = Environment.IsPrivilegedProcess,
        };
        foreach (ContainerRecord r in records)
        {
            token.ThrowIfCancellationRequested();
            var item = new ContainerReport
            {
                Record = r,
                Stats = snapshot.Containers.FirstOrDefault(s => s.Id == r.Id),
                Events = await containers.GetEventsAsync(r.Id, EventsPerContainer),
            };
            if (r.Status == ContainerStatus.Running)
            {
                ContainerStatsDetail detail = await stats.GetOneAsync(r.Id);
                item.Stats = detail.Container;
                item.Processes = detail.Processes
                    .OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.MemoryBytes)
                    .Take(TopProcesses).ToList();
                item.ProcessCount = detail.Processes.Count;
                try
                {
                    item.Packages = await packages.ListAsync(r.Id);
                }
                catch (Exception e) when (e is PackageException or NotRootException or InvalidOperationException)
                {
                    // The rest of the report is still worth having.
                    logger.LogWarning(e, "report: can't list the packages of {Id}", r.Id);
                    item.PackagesError = e is NotRootException
                        ? "The API isn't running as root, so packages can't be read."
                        : e.Message;
                }
            }
            report.Containers.Add(item);
        }
        return ReportDocument.Render(report);
    }

    private async Task SampleAsync(List<ContainerRecord> records, long? groupId)
    {
        await stats.GetAllAsync(groupId);
        foreach (ContainerRecord r in records.Where(r => r.Status == ContainerStatus.Running))
        {
            await stats.GetOneAsync(r.Id); // process CPU needs a first sample too
        }
    }
}

public class Report
{
    public DateTime Time { get; set; }
    public HostStats Host { get; set; } = new();
    /// <summary>A report of one container (no summary table).</summary>
    public bool Single { get; set; }
    /// <summary>What the report covers, e.g. the group's name (null: every container).</summary>
    public string? Title { get; set; }
    public bool Root { get; set; }
    public List<ContainerReport> Containers { get; set; } = [];
}

public class ContainerReport
{
    public ContainerRecord Record { get; set; } = new();
    public ContainerStats? Stats { get; set; }
    public List<ProcessStats> Processes { get; set; } = [];
    public int ProcessCount { get; set; }
    /// <summary>Null when the container isn't running (apk runs inside it).</summary>
    public List<PackageInfo>? Packages { get; set; }
    public string? PackagesError { get; set; }
    public List<ContainerEvent> Events { get; set; } = [];
}

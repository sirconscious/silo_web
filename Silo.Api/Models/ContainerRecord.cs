namespace Silo.Api.Models;

/// <summary>Container statuses, as stored in containers.status.</summary>
public static class ContainerStatus
{
    public const string Created = "created"; // saved, never started
    public const string Running = "running";
    public const string Stopped = "stopped";
}

/// <summary>One row of the containers table. Also what the API returns.</summary>
public class ContainerRecord
{
    public string Id { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Memory { get; set; } = "";
    public int CpuPercent { get; set; }
    public int MaxPids { get; set; }
    public string Ip { get; set; } = "";
    public string Status { get; set; } = ContainerStatus.Created;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? StoppedAt { get; set; }
    /// <summary>The group (tenant) that owns the container.</summary>
    public long GroupId { get; set; }
    public string GroupName { get; set; } = "";
}

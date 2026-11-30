namespace Silo.Api.Models;

/// <summary>One row of the container_events table.</summary>
public class ContainerEvent
{
    public long Id { get; set; }
    public string ContainerId { get; set; } = "";
    public string Type { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

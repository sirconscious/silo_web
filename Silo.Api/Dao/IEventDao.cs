using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>Data access for the container_events table.</summary>
public interface IEventDao
{
    Task<List<ContainerEvent>> GetByContainerAsync(string containerId, int limit);
    Task InsertAsync(string containerId, string type, string message);
}

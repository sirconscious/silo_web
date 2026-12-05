using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>Data access for the container_events table.</summary>
public interface IEventDao
{
    Task<List<ContainerEvent>> GetByContainerAsync(string containerId, int limit);
    Task InsertAsync(string containerId, string type, string message);

    /// <summary>One page of events across all containers, filtered (Logs page).</summary>
    Task<EventPage> SearchAsync(EventQuery query);

    /// <summary>Every event matching the filters, newest first, read one by one (CSV export).</summary>
    IAsyncEnumerable<EventRow> StreamAsync(EventQuery query, CancellationToken token);

    /// <summary>The event types that exist, for the filter.</summary>
    Task<List<string>> GetTypesAsync();
}

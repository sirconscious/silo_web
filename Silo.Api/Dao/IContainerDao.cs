using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>Data access for the containers table.</summary>
public interface IContainerDao
{
    /// <summary>Every container (groupId null) or the containers of one group.</summary>
    Task<List<ContainerRecord>> GetAllAsync(long? groupId);
    Task<int> CountByGroupAsync(long groupId);
    Task<ContainerRecord?> GetByIdAsync(string id);
    /// <summary>The IPs of every saved container (reserved, even if never started).</summary>
    Task<HashSet<string>> GetUsedIpsAsync();
    Task InsertAsync(ContainerRecord container);
    /// <summary>Saves the limits, status and timestamps of an existing row. Returns false if no row has that id.</summary>
    Task<bool> UpdateAsync(ContainerRecord container);
    /// <summary>Returns false if no row has that id.</summary>
    Task<bool> DeleteAsync(string id);
}

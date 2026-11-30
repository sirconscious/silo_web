using Npgsql;
using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>ADO.NET (Npgsql) implementation of IEventDao.</summary>
public class EventDao(NpgsqlDataSource dataSource) : IEventDao
{
    public async Task<List<ContainerEvent>> GetByContainerAsync(string containerId, int limit)
    {
        // Newest first.
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            SELECT id, container_id, type, message, created_at
            FROM container_events
            WHERE container_id = $1
            ORDER BY id DESC
            LIMIT $2
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = containerId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = limit });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        var list = new List<ContainerEvent>();
        while (await reader.ReadAsync())
        {
            list.Add(new ContainerEvent
            {
                Id = reader.GetInt64(0),
                ContainerId = reader.GetString(1),
                Type = reader.GetString(2),
                Message = reader.GetString(3),
                CreatedAt = reader.GetDateTime(4),
            });
        }
        return list;
    }

    public async Task InsertAsync(string containerId, string type, string message)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            "INSERT INTO container_events (container_id, type, message) VALUES ($1, $2, $3)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = containerId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = type });
        cmd.Parameters.Add(new NpgsqlParameter { Value = message });
        await cmd.ExecuteNonQueryAsync();
    }
}

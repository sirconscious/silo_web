using Npgsql;
using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>
/// ADO.NET (Npgsql) implementation of IContainerDao. Every query uses
/// parameters ($1, $2...), never string concatenation.
/// </summary>
public class ContainerDao(NpgsqlDataSource dataSource) : IContainerDao
{
    // With the group's name. LEFT JOIN: rows made before groups existed have
    // no group until StartupTasks moves them to the Default group.
    private const string Select = """
        SELECT c.id, c.hostname, c.memory, c.cpu_percent, c.max_pids, c.ip, c.status,
               c.created_at, c.updated_at, c.started_at, c.stopped_at, COALESCE(c.group_id, 0), COALESCE(g.name, '')
        FROM containers c LEFT JOIN groups g ON g.id = c.group_id
        """;

    public async Task<List<ContainerRecord>> GetAllAsync(long? groupId)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(groupId == null
            ? $"{Select} ORDER BY c.created_at"
            : $"{Select} WHERE c.group_id = $1 ORDER BY c.created_at");
        if (groupId != null) cmd.Parameters.Add(new NpgsqlParameter { Value = groupId.Value });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        var list = new List<ContainerRecord>();
        while (await reader.ReadAsync())
        {
            list.Add(Map(reader));
        }
        return list;
    }

    public async Task<ContainerRecord?> GetByIdAsync(string id)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            $"{Select} WHERE c.id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = id });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? Map(reader) : null;
    }

    public async Task<HashSet<string>> GetUsedIpsAsync()
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("SELECT ip FROM containers");
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        var ips = new HashSet<string>();
        while (await reader.ReadAsync())
        {
            ips.Add(reader.GetString(0));
        }
        return ips;
    }

    public async Task<int> CountByGroupAsync(long groupId)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("SELECT count(*) FROM containers WHERE group_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = groupId });
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    public async Task InsertAsync(ContainerRecord c)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            INSERT INTO containers (id, hostname, memory, cpu_percent, max_pids, ip, status, group_id)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            RETURNING created_at, updated_at
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Id });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Hostname });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Memory });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.CpuPercent });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.MaxPids });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Ip });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Status });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.GroupId });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        c.CreatedAt = reader.GetDateTime(0);
        c.UpdatedAt = reader.GetDateTime(1);
    }

    public async Task<bool> UpdateAsync(ContainerRecord c)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            UPDATE containers
            SET memory = $2, cpu_percent = $3, max_pids = $4, status = $5,
                started_at = $6, stopped_at = $7, updated_at = now()
            WHERE id = $1
            RETURNING updated_at
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Id });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Memory });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.CpuPercent });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.MaxPids });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Status });
        cmd.Parameters.Add(new NpgsqlParameter<DateTime?> { TypedValue = c.StartedAt });
        cmd.Parameters.Add(new NpgsqlParameter<DateTime?> { TypedValue = c.StoppedAt });
        object? updatedAt = await cmd.ExecuteScalarAsync();
        if (updatedAt is not DateTime value)
        {
            return false;
        }
        c.UpdatedAt = value;
        return true;
    }

    public async Task<bool> DeleteAsync(string id)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("DELETE FROM containers WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = id });
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    // Column order matches the Select constant.
    private static ContainerRecord Map(NpgsqlDataReader r) => new()
    {
        Id = r.GetString(0),
        Hostname = r.GetString(1),
        Memory = r.GetString(2),
        CpuPercent = r.GetInt32(3),
        MaxPids = r.GetInt32(4),
        Ip = r.GetString(5),
        Status = r.GetString(6),
        CreatedAt = r.GetDateTime(7),
        UpdatedAt = r.GetDateTime(8),
        StartedAt = r.IsDBNull(9) ? null : r.GetDateTime(9),
        StoppedAt = r.IsDBNull(10) ? null : r.GetDateTime(10),
        GroupId = r.GetInt64(11),
        GroupName = r.GetString(12),
    };
}

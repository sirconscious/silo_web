using Npgsql;
using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>
/// ADO.NET (Npgsql) implementation of IContainerDao. Every query uses
/// parameters ($1, $2...), never string concatenation.
/// </summary>
public class ContainerDao(NpgsqlDataSource dataSource) : IContainerDao
{
    private const string Columns =
        "id, hostname, memory, cpu_percent, max_pids, ip, status, created_at, updated_at, started_at, stopped_at";

    public async Task<List<ContainerRecord>> GetAllAsync()
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            $"SELECT {Columns} FROM containers ORDER BY created_at");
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
            $"SELECT {Columns} FROM containers WHERE id = $1");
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

    public async Task InsertAsync(ContainerRecord c)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            INSERT INTO containers (id, hostname, memory, cpu_percent, max_pids, ip, status)
            VALUES ($1, $2, $3, $4, $5, $6, $7)
            RETURNING created_at, updated_at
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Id });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Hostname });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Memory });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.CpuPercent });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.MaxPids });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Ip });
        cmd.Parameters.Add(new NpgsqlParameter { Value = c.Status });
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

    // Column order matches the Columns constant.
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
    };
}

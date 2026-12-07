using System.Security.Cryptography;
using Npgsql;

namespace Silo.Api.Data;

/// <summary>One-time and every-startup jobs that need the database.</summary>
public static class StartupTasks
{
    /// <summary>
    /// The key that signs login tokens. Jwt:Key (base64, at least 32 bytes)
    /// if configured; otherwise one is generated on the first start and kept
    /// in app_settings, so restarting the API doesn't log everyone out.
    /// </summary>
    public static async Task<byte[]> GetJwtKeyAsync(NpgsqlDataSource dataSource, IConfiguration config)
    {
        string? configured = config["Jwt:Key"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            byte[] key = Convert.FromBase64String(configured);
            if (key.Length < 32) throw new InvalidOperationException("Jwt:Key must be at least 32 bytes (base64)");
            return key;
        }
        string fresh = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        // Insert only if missing, then read what's there (two APIs starting at once agree).
        await using (NpgsqlCommand insert = dataSource.CreateCommand(
            "INSERT INTO app_settings (name, value) VALUES ('jwt_key', $1) ON CONFLICT (name) DO NOTHING"))
        {
            insert.Parameters.Add(new NpgsqlParameter { Value = fresh });
            await insert.ExecuteNonQueryAsync();
        }
        await using NpgsqlCommand read = dataSource.CreateCommand("SELECT value FROM app_settings WHERE name = 'jwt_key'");
        return Convert.FromBase64String((string)(await read.ExecuteScalarAsync())!);
    }

    /// <summary>
    /// Containers made before groups existed have no group: they go to a
    /// group named "Default" (active, created here), and then the column
    /// becomes NOT NULL. Events get their container's group. Safe to run
    /// at every start: it does nothing once everything has a group.
    /// </summary>
    public static async Task MigrateLegacyContainersAsync(NpgsqlDataSource dataSource, ILogger logger)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync();
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync();
        long orphans = (long)(await new NpgsqlCommand(
            "SELECT count(*) FROM containers WHERE group_id IS NULL", conn, tx).ExecuteScalarAsync())!;
        if (orphans > 0)
        {
            // Quotas big enough for what already exists.
            await new NpgsqlCommand("""
                INSERT INTO groups (name, description, status, max_containers, max_memory, max_cpu_percent, max_pids, reviewed_at)
                SELECT 'Default', 'Containers created before groups existed', 'active', 253, '4G', 100, 1024, now()
                WHERE NOT EXISTS (SELECT 1 FROM groups WHERE lower(name) = 'default')
                """, conn, tx).ExecuteNonQueryAsync();
            await new NpgsqlCommand("""
                UPDATE containers SET group_id = (SELECT id FROM groups WHERE lower(name) = 'default')
                WHERE group_id IS NULL
                """, conn, tx).ExecuteNonQueryAsync();
            logger.LogInformation("moved {Count} containers made before groups to the Default group", orphans);
        }
        await new NpgsqlCommand("ALTER TABLE containers ALTER COLUMN group_id SET NOT NULL", conn, tx).ExecuteNonQueryAsync();
        // Events written by an older API (or before the column existed).
        await new NpgsqlCommand("""
            UPDATE container_events e SET group_id = c.group_id
            FROM containers c
            WHERE e.group_id IS NULL AND c.id = e.container_id
            """, conn, tx).ExecuteNonQueryAsync();
        await tx.CommitAsync();
    }

    /// <summary>A group without an owner (the Default group) gets the oldest admin as owner.</summary>
    public static async Task AdoptOwnerlessGroupsAsync(NpgsqlDataSource dataSource)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            INSERT INTO group_members (group_id, user_id, role)
            SELECT g.id, (SELECT id FROM users WHERE role = 'admin' AND NOT disabled ORDER BY id LIMIT 1), 'owner'
            FROM groups g
            WHERE NOT EXISTS (SELECT 1 FROM group_members m WHERE m.group_id = g.id AND m.role = 'owner')
              AND EXISTS (SELECT 1 FROM users WHERE role = 'admin' AND NOT disabled)
            ON CONFLICT (group_id, user_id) DO UPDATE SET role = 'owner', blocked = FALSE
            """);
        await cmd.ExecuteNonQueryAsync();
    }
}

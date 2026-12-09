using Npgsql;
using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>Data access for the users table.</summary>
public interface IUserDao
{
    Task<UserRecord?> GetByIdAsync(long id);
    /// <summary>The email must already be normalized (trimmed, lowercase).</summary>
    Task<UserRecord?> GetByEmailAsync(string email);
    Task<List<UserRecord>> GetAllAsync();
    Task<int> CountAdminsAsync();
    /// <summary>Sets Id and CreatedAt. A taken email throws a unique violation (409).</summary>
    Task InsertAsync(UserRecord user);
    /// <summary>Saves name, role, disabled, password hash and token version.</summary>
    Task<bool> UpdateAsync(UserRecord user);
    Task TouchLoginAsync(long id);
    Task<bool> DeleteAsync(long id);
}

public class UserDao(NpgsqlDataSource dataSource) : IUserDao
{
    private const string Columns =
        "id, email, name, password_hash, role, disabled, token_version, created_at, last_login_at, " +
        "EXISTS (SELECT 1 FROM user_totp t WHERE t.user_id = users.id AND t.enabled)";

    public Task<UserRecord?> GetByIdAsync(long id) => OneAsync($"SELECT {Columns} FROM users WHERE id = $1", id);

    public Task<UserRecord?> GetByEmailAsync(string email) =>
        OneAsync($"SELECT {Columns} FROM users WHERE email = $1", email);

    public async Task<List<UserRecord>> GetAllAsync()
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand($"SELECT {Columns} FROM users ORDER BY id");
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        var list = new List<UserRecord>();
        while (await reader.ReadAsync()) list.Add(Map(reader));
        return list;
    }

    public async Task<int> CountAdminsAsync()
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            "SELECT count(*) FROM users WHERE role = 'admin' AND NOT disabled");
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    public async Task InsertAsync(UserRecord u)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            INSERT INTO users (email, name, password_hash, role)
            VALUES ($1, $2, $3, $4)
            RETURNING id, created_at
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.Email });
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.Name });
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.PasswordHash });
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.Role });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        u.Id = reader.GetInt64(0);
        u.CreatedAt = reader.GetDateTime(1);
    }

    public async Task<bool> UpdateAsync(UserRecord u)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            UPDATE users SET name = $2, role = $3, disabled = $4, password_hash = $5, token_version = $6
            WHERE id = $1
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.Id });
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.Name });
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.Role });
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.Disabled });
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.PasswordHash });
        cmd.Parameters.Add(new NpgsqlParameter { Value = u.TokenVersion });
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task TouchLoginAsync(long id)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("UPDATE users SET last_login_at = now() WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = id });
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<bool> DeleteAsync(long id)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("DELETE FROM users WHERE id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = id });
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    private async Task<UserRecord?> OneAsync(string sql, object value)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(sql);
        cmd.Parameters.Add(new NpgsqlParameter { Value = value });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        return await reader.ReadAsync() ? Map(reader) : null;
    }

    // Column order matches the Columns constant.
    private static UserRecord Map(NpgsqlDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Email = r.GetString(1),
        Name = r.GetString(2),
        PasswordHash = r.GetString(3),
        Role = r.GetString(4),
        Disabled = r.GetBoolean(5),
        TokenVersion = r.GetInt32(6),
        CreatedAt = r.GetDateTime(7),
        LastLoginAt = r.IsDBNull(8) ? null : r.GetDateTime(8),
        TwoFactorEnabled = r.GetBoolean(9),
    };
}

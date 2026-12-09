using Npgsql;
using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>Data access for the group_invites table.</summary>
public interface IInviteDao
{
    Task<InviteRecord?> GetByIdAsync(long id);
    Task<InviteRecord?> GetByTokenHashAsync(string tokenHash);
    /// <summary>Pending, not expired invites sent to this email (the user's notifications).</summary>
    Task<List<InviteRecord>> GetPendingForEmailAsync(string email);
    /// <summary>The group's invites, newest first (pending ones and the last answered ones).</summary>
    Task<List<InviteRecord>> GetForGroupAsync(long groupId, int limit);
    /// <summary>Sets Id and CreatedAt. A second pending invite for the same email throws a unique violation.</summary>
    Task InsertAsync(InviteRecord invite);
    /// <summary>Only changes a pending invite. False if it wasn't pending anymore.</summary>
    Task<bool> SetStatusAsync(long id, string status);
    /// <summary>A new link for a pending invite: new token hash and expiry. False if it isn't pending.</summary>
    Task<bool> RenewTokenAsync(long id, string tokenHash, DateTime expiresAt);
    /// <summary>Revokes every pending invite of an email in a group (when blocked or added directly).</summary>
    Task RevokePendingAsync(long groupId, string email);
}

public class InviteDao(NpgsqlDataSource dataSource) : IInviteDao
{
    // Expired pending invites read as "expired"; the stored status stays pending.
    private const string Select = """
        SELECT i.id, i.group_id, g.name, i.email, i.role, i.token_hash, i.invited_by, u.name,
               CASE WHEN i.status = 'pending' AND i.expires_at < now() THEN 'expired' ELSE i.status END,
               i.created_at, i.expires_at, i.responded_at
        FROM group_invites i
        JOIN groups g ON g.id = i.group_id
        LEFT JOIN users u ON u.id = i.invited_by
        """;

    public async Task<InviteRecord?> GetByIdAsync(long id) =>
        (await ListAsync($"{Select} WHERE i.id = $1", id)).FirstOrDefault();

    public async Task<InviteRecord?> GetByTokenHashAsync(string tokenHash) =>
        (await ListAsync($"{Select} WHERE i.token_hash = $1", tokenHash)).FirstOrDefault();

    public Task<List<InviteRecord>> GetPendingForEmailAsync(string email) => ListAsync(
        $"{Select} WHERE i.email = $1 AND i.status = 'pending' AND i.expires_at > now() ORDER BY i.id DESC", email);

    public Task<List<InviteRecord>> GetForGroupAsync(long groupId, int limit) => ListAsync(
        $"{Select} WHERE i.group_id = $1 ORDER BY (i.status = 'pending') DESC, i.id DESC LIMIT $2", groupId, limit);

    public async Task InsertAsync(InviteRecord i)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            INSERT INTO group_invites (group_id, email, role, token_hash, invited_by, expires_at)
            VALUES ($1, $2, $3, $4, $5, $6)
            RETURNING id, created_at
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = i.GroupId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = i.Email });
        cmd.Parameters.Add(new NpgsqlParameter { Value = i.Role });
        cmd.Parameters.Add(new NpgsqlParameter { Value = i.TokenHash });
        cmd.Parameters.Add(new NpgsqlParameter<long?> { TypedValue = i.InvitedBy });
        cmd.Parameters.Add(new NpgsqlParameter { Value = i.ExpiresAt });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        i.Id = reader.GetInt64(0);
        i.CreatedAt = reader.GetDateTime(1);
    }

    public async Task<bool> SetStatusAsync(long id, string status)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            UPDATE group_invites SET status = $2, responded_at = now()
            WHERE id = $1 AND status = 'pending'
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = id });
        cmd.Parameters.Add(new NpgsqlParameter { Value = status });
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> RenewTokenAsync(long id, string tokenHash, DateTime expiresAt)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            "UPDATE group_invites SET token_hash = $2, expires_at = $3 WHERE id = $1 AND status = 'pending'");
        cmd.Parameters.Add(new NpgsqlParameter { Value = id });
        cmd.Parameters.Add(new NpgsqlParameter { Value = tokenHash });
        cmd.Parameters.Add(new NpgsqlParameter { Value = expiresAt });
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task RevokePendingAsync(long groupId, string email)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            UPDATE group_invites SET status = 'revoked', responded_at = now()
            WHERE group_id = $1 AND email = $2 AND status = 'pending'
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = groupId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = email });
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<List<InviteRecord>> ListAsync(string sql, params object[] values)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(sql);
        foreach (object v in values) cmd.Parameters.Add(new NpgsqlParameter { Value = v });
        await using NpgsqlDataReader r = await cmd.ExecuteReaderAsync();
        var list = new List<InviteRecord>();
        while (await r.ReadAsync())
        {
            list.Add(new InviteRecord
            {
                Id = r.GetInt64(0),
                GroupId = r.GetInt64(1),
                GroupName = r.GetString(2),
                Email = r.GetString(3),
                Role = r.GetString(4),
                TokenHash = r.GetString(5),
                InvitedBy = r.IsDBNull(6) ? null : r.GetInt64(6),
                InvitedByName = r.IsDBNull(7) ? null : r.GetString(7),
                Status = r.GetString(8),
                CreatedAt = r.GetDateTime(9),
                ExpiresAt = r.GetDateTime(10),
                RespondedAt = r.IsDBNull(11) ? null : r.GetDateTime(11),
            });
        }
        return list;
    }
}

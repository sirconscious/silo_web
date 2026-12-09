using Npgsql;

namespace Silo.Api.Dao;

/// <summary>A user's two-factor state (user_totp). Secrets are still encrypted here.</summary>
public class TotpRecord
{
    public long UserId { get; set; }
    public string? Secret { get; set; }
    public string? PendingSecret { get; set; }
    public bool Enabled { get; set; }
    public long? LastStep { get; set; }
    public DateTime? EnabledAt { get; set; }
}

/// <summary>Data access for user_totp and user_recovery_codes.</summary>
public interface ITwoFactorDao
{
    Task<TotpRecord?> GetAsync(long userId);
    /// <summary>Keeps a new secret waiting for its first code (doesn't touch an enabled one).</summary>
    Task SetPendingAsync(long userId, string protectedSecret);
    /// <summary>Pending secret becomes the secret, with new recovery codes (one transaction).</summary>
    Task EnableAsync(long userId, long step, IEnumerable<string> codeHashes);
    /// <summary>Accepts a time step only if it is later than the last one used (no replay).</summary>
    Task<bool> TryUseStepAsync(long userId, long step);
    /// <summary>Marks an unused recovery code as used. False if there is none.</summary>
    Task<bool> TryUseRecoveryCodeAsync(long userId, string codeHash);
    Task ReplaceRecoveryCodesAsync(long userId, IEnumerable<string> codeHashes);
    Task<int> CountUnusedRecoveryCodesAsync(long userId);
    /// <summary>Turns two-factor off: removes the secret and the recovery codes.</summary>
    Task<bool> DeleteAsync(long userId);
}

public class TwoFactorDao(NpgsqlDataSource dataSource) : ITwoFactorDao
{
    public async Task<TotpRecord?> GetAsync(long userId)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            "SELECT user_id, secret, pending_secret, enabled, last_step, enabled_at FROM user_totp WHERE user_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = userId });
        await using NpgsqlDataReader r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new TotpRecord
        {
            UserId = r.GetInt64(0),
            Secret = r.IsDBNull(1) ? null : r.GetString(1),
            PendingSecret = r.IsDBNull(2) ? null : r.GetString(2),
            Enabled = r.GetBoolean(3),
            LastStep = r.IsDBNull(4) ? null : r.GetInt64(4),
            EnabledAt = r.IsDBNull(5) ? null : r.GetDateTime(5),
        };
    }

    public async Task SetPendingAsync(long userId, string protectedSecret)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            INSERT INTO user_totp (user_id, pending_secret) VALUES ($1, $2)
            ON CONFLICT (user_id) DO UPDATE SET pending_secret = $2
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = userId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = protectedSecret });
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task EnableAsync(long userId, long step, IEnumerable<string> codeHashes)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync();
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand("""
            UPDATE user_totp SET secret = pending_secret, pending_secret = NULL, enabled = TRUE,
                   last_step = $2, enabled_at = now()
            WHERE user_id = $1 AND pending_secret IS NOT NULL
            """, conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = userId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = step });
            await cmd.ExecuteNonQueryAsync();
        }
        await ReplaceCodesAsync(conn, tx, userId, codeHashes);
        await tx.CommitAsync();
    }

    public async Task<bool> TryUseStepAsync(long userId, long step)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            "UPDATE user_totp SET last_step = $2 WHERE user_id = $1 AND enabled AND (last_step IS NULL OR last_step < $2)");
        cmd.Parameters.Add(new NpgsqlParameter { Value = userId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = step });
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> TryUseRecoveryCodeAsync(long userId, string codeHash)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            "UPDATE user_recovery_codes SET used_at = now() WHERE user_id = $1 AND code_hash = $2 AND used_at IS NULL");
        cmd.Parameters.Add(new NpgsqlParameter { Value = userId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = codeHash });
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task ReplaceRecoveryCodesAsync(long userId, IEnumerable<string> codeHashes)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync();
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync();
        await ReplaceCodesAsync(conn, tx, userId, codeHashes);
        await tx.CommitAsync();
    }

    public async Task<int> CountUnusedRecoveryCodesAsync(long userId)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            "SELECT count(*) FROM user_recovery_codes WHERE user_id = $1 AND used_at IS NULL");
        cmd.Parameters.Add(new NpgsqlParameter { Value = userId });
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    public async Task<bool> DeleteAsync(long userId)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync();
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync();
        await using (var codes = new NpgsqlCommand("DELETE FROM user_recovery_codes WHERE user_id = $1", conn, tx))
        {
            codes.Parameters.Add(new NpgsqlParameter { Value = userId });
            await codes.ExecuteNonQueryAsync();
        }
        int n;
        await using (var totp = new NpgsqlCommand("DELETE FROM user_totp WHERE user_id = $1", conn, tx))
        {
            totp.Parameters.Add(new NpgsqlParameter { Value = userId });
            n = await totp.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
        return n > 0;
    }

    private static async Task ReplaceCodesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long userId, IEnumerable<string> codeHashes)
    {
        await using (var del = new NpgsqlCommand("DELETE FROM user_recovery_codes WHERE user_id = $1", conn, tx))
        {
            del.Parameters.Add(new NpgsqlParameter { Value = userId });
            await del.ExecuteNonQueryAsync();
        }
        foreach (string hash in codeHashes)
        {
            await using var ins = new NpgsqlCommand(
                "INSERT INTO user_recovery_codes (user_id, code_hash) VALUES ($1, $2)", conn, tx);
            ins.Parameters.Add(new NpgsqlParameter { Value = userId });
            ins.Parameters.Add(new NpgsqlParameter { Value = hash });
            await ins.ExecuteNonQueryAsync();
        }
    }
}

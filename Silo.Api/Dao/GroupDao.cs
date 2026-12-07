using Npgsql;
using Silo.Api.Models;

namespace Silo.Api.Dao;

/// <summary>Data access for the groups and group_members tables.</summary>
public interface IGroupDao
{
    Task<GroupRecord?> GetByIdAsync(long id);

    /// <summary>
    /// Groups with counts, the owner and the role of <paramref name="viewerId"/>
    /// (MyRole is "" when they aren't an unblocked member). onlyMine: only
    /// the groups where the viewer is an unblocked member. status: filter.
    /// </summary>
    Task<List<GroupView>> GetViewsAsync(long viewerId, bool onlyMine, string? status = null, long? groupId = null);

    /// <summary>Creates the group and makes ownerId its owner, in one transaction.</summary>
    Task InsertAsync(GroupRecord group, long ownerId);
    Task UpdateInfoAsync(long id, string name, string description);
    Task SetStatusAsync(long id, string status, string reason, long reviewerId);
    Task SetQuotaAsync(GroupRecord group);
    Task<bool> DeleteAsync(long id);

    Task<GroupMember?> GetMemberAsync(long groupId, long userId);
    /// <summary>Most powerful role first, then by name.</summary>
    Task<List<GroupMember>> GetMembersAsync(long groupId);
    Task AddMemberAsync(long groupId, long userId, string role);
    Task SetRoleAsync(long groupId, long userId, string role);
    /// <summary>The owner becomes co-owner and newOwner becomes owner, in one transaction.</summary>
    Task TransferOwnershipAsync(long groupId, long oldOwner, long newOwner);
    Task SetBlockedAsync(long groupId, long userId, bool blocked);
    Task<bool> RemoveMemberAsync(long groupId, long userId);

    /// <summary>Every membership of every user (admin's user list), by user id.</summary>
    Task<Dictionary<long, List<Membership>>> GetAllMembershipsAsync();
}

public class GroupDao(NpgsqlDataSource dataSource) : IGroupDao
{
    private const string Columns =
        "g.id, g.name, g.description, g.status, g.status_reason, g.max_containers, g.max_memory, " +
        "g.max_cpu_percent, g.max_pids, g.created_by, g.created_at, g.reviewed_at";

    public async Task<GroupRecord?> GetByIdAsync(long id)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand($"SELECT {Columns} FROM groups g WHERE g.id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = id });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;
        var g = new GroupRecord();
        Fill(g, reader);
        return g;
    }

    public async Task<List<GroupView>> GetViewsAsync(long viewerId, bool onlyMine, string? status, long? groupId)
    {
        var where = new List<string> { "TRUE" };
        await using NpgsqlCommand cmd = dataSource.CreateCommand();
        cmd.Parameters.Add(new NpgsqlParameter { Value = viewerId });
        if (onlyMine) where.Add("my.user_id IS NOT NULL");
        if (status != null)
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = status });
            where.Add($"g.status = ${cmd.Parameters.Count}");
        }
        if (groupId != null)
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = groupId.Value });
            where.Add($"g.id = ${cmd.Parameters.Count}");
        }
        cmd.CommandText = $"""
            SELECT {Columns},
                   (SELECT count(*) FROM containers c WHERE c.group_id = g.id),
                   (SELECT count(*) FROM group_members m WHERE m.group_id = g.id AND NOT m.blocked),
                   o.name, o.email, COALESCE(my.role, '')
            FROM groups g
            LEFT JOIN group_members om ON om.group_id = g.id AND om.role = 'owner'
            LEFT JOIN users o ON o.id = om.user_id
            LEFT JOIN group_members my ON my.group_id = g.id AND my.user_id = $1 AND NOT my.blocked
            WHERE {string.Join(" AND ", where)}
            ORDER BY lower(g.name)
            """;
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        var list = new List<GroupView>();
        while (await reader.ReadAsync())
        {
            var v = new GroupView();
            Fill(v, reader);
            v.ContainerCount = (int)reader.GetInt64(12);
            v.MemberCount = (int)reader.GetInt64(13);
            v.OwnerName = reader.IsDBNull(14) ? null : reader.GetString(14);
            v.OwnerEmail = reader.IsDBNull(15) ? null : reader.GetString(15);
            v.MyRole = reader.GetString(16);
            list.Add(v);
        }
        return list;
    }

    public async Task InsertAsync(GroupRecord g, long ownerId)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync();
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO groups (name, description, status, max_containers, max_memory, max_cpu_percent, max_pids, created_by)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            RETURNING id, created_at
            """, conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = g.Name });
            cmd.Parameters.Add(new NpgsqlParameter { Value = g.Description });
            cmd.Parameters.Add(new NpgsqlParameter { Value = g.Status });
            cmd.Parameters.Add(new NpgsqlParameter { Value = g.MaxContainers });
            cmd.Parameters.Add(new NpgsqlParameter { Value = g.MaxMemory });
            cmd.Parameters.Add(new NpgsqlParameter { Value = g.MaxCpuPercent });
            cmd.Parameters.Add(new NpgsqlParameter { Value = g.MaxPids });
            cmd.Parameters.Add(new NpgsqlParameter { Value = ownerId });
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
            await reader.ReadAsync();
            g.Id = reader.GetInt64(0);
            g.CreatedAt = reader.GetDateTime(1);
            g.CreatedBy = ownerId;
        }
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO group_members (group_id, user_id, role) VALUES ($1, $2, 'owner')", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = g.Id });
            cmd.Parameters.Add(new NpgsqlParameter { Value = ownerId });
            await cmd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    public Task UpdateInfoAsync(long id, string name, string description) =>
        ExecAsync("UPDATE groups SET name = $2, description = $3 WHERE id = $1", id, name, description);

    public Task SetStatusAsync(long id, string status, string reason, long reviewerId) => ExecAsync(
        "UPDATE groups SET status = $2, status_reason = $3, reviewed_by = $4, reviewed_at = now() WHERE id = $1",
        id, status, reason, reviewerId);

    public Task SetQuotaAsync(GroupRecord g) => ExecAsync("""
        UPDATE groups SET max_containers = $2, max_memory = $3, max_cpu_percent = $4, max_pids = $5
        WHERE id = $1
        """, g.Id, g.MaxContainers, g.MaxMemory, g.MaxCpuPercent, g.MaxPids);

    public async Task<bool> DeleteAsync(long id) => await ExecAsync("DELETE FROM groups WHERE id = $1", id) > 0;

    public async Task<GroupMember?> GetMemberAsync(long groupId, long userId)
    {
        List<GroupMember> list = await MembersAsync("m.group_id = $1 AND m.user_id = $2", groupId, userId);
        return list.FirstOrDefault();
    }

    public async Task<List<GroupMember>> GetMembersAsync(long groupId)
    {
        List<GroupMember> list = await MembersAsync("m.group_id = $1", groupId);
        return list.OrderBy(m => m.Blocked)
            .ThenBy(m => Services.Auth.GroupRoles.Rank(m.Role))
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task AddMemberAsync(long groupId, long userId, string role) =>
        ExecAsync("INSERT INTO group_members (group_id, user_id, role) VALUES ($1, $2, $3)", groupId, userId, role);

    public Task SetRoleAsync(long groupId, long userId, string role) =>
        ExecAsync("UPDATE group_members SET role = $3 WHERE group_id = $1 AND user_id = $2", groupId, userId, role);

    public async Task TransferOwnershipAsync(long groupId, long oldOwner, long newOwner)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync();
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync();
        // The old owner steps down first: the one-owner index would refuse two.
        foreach ((long user, string role) in new[] { (oldOwner, "coowner"), (newOwner, "owner") })
        {
            await using var cmd = new NpgsqlCommand(
                "UPDATE group_members SET role = $3, blocked = FALSE WHERE group_id = $1 AND user_id = $2", conn, tx);
            cmd.Parameters.Add(new NpgsqlParameter { Value = groupId });
            cmd.Parameters.Add(new NpgsqlParameter { Value = user });
            cmd.Parameters.Add(new NpgsqlParameter { Value = role });
            await cmd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    public Task SetBlockedAsync(long groupId, long userId, bool blocked) =>
        ExecAsync("UPDATE group_members SET blocked = $3 WHERE group_id = $1 AND user_id = $2", groupId, userId, blocked);

    public async Task<bool> RemoveMemberAsync(long groupId, long userId) =>
        await ExecAsync("DELETE FROM group_members WHERE group_id = $1 AND user_id = $2", groupId, userId) > 0;

    public async Task<Dictionary<long, List<Membership>>> GetAllMembershipsAsync()
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            SELECT m.user_id, m.group_id, g.name, m.role, m.blocked
            FROM group_members m JOIN groups g ON g.id = m.group_id
            ORDER BY lower(g.name)
            """);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        var result = new Dictionary<long, List<Membership>>();
        while (await reader.ReadAsync())
        {
            long user = reader.GetInt64(0);
            if (!result.TryGetValue(user, out List<Membership>? list)) result[user] = list = [];
            list.Add(new Membership
            {
                GroupId = reader.GetInt64(1),
                GroupName = reader.GetString(2),
                Role = reader.GetString(3),
                Blocked = reader.GetBoolean(4),
            });
        }
        return result;
    }

    private async Task<List<GroupMember>> MembersAsync(string where, params object[] values)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand($"""
            SELECT m.group_id, m.user_id, u.name, u.email, m.role, m.blocked, m.joined_at
            FROM group_members m JOIN users u ON u.id = m.user_id
            WHERE {where}
            """);
        foreach (object v in values) cmd.Parameters.Add(new NpgsqlParameter { Value = v });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        var list = new List<GroupMember>();
        while (await reader.ReadAsync())
        {
            list.Add(new GroupMember
            {
                GroupId = reader.GetInt64(0),
                UserId = reader.GetInt64(1),
                Name = reader.GetString(2),
                Email = reader.GetString(3),
                Role = reader.GetString(4),
                Blocked = reader.GetBoolean(5),
                JoinedAt = reader.GetDateTime(6),
            });
        }
        return list;
    }

    private async Task<int> ExecAsync(string sql, params object[] values)
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(sql);
        foreach (object v in values) cmd.Parameters.Add(new NpgsqlParameter { Value = v });
        return await cmd.ExecuteNonQueryAsync();
    }

    // Column order matches the Columns constant.
    private static void Fill(GroupRecord g, NpgsqlDataReader r)
    {
        g.Id = r.GetInt64(0);
        g.Name = r.GetString(1);
        g.Description = r.GetString(2);
        g.Status = r.GetString(3);
        g.StatusReason = r.GetString(4);
        g.MaxContainers = r.GetInt32(5);
        g.MaxMemory = r.GetString(6);
        g.MaxCpuPercent = r.GetInt32(7);
        g.MaxPids = r.GetInt32(8);
        g.CreatedBy = r.IsDBNull(9) ? null : r.GetInt64(9);
        g.CreatedAt = r.GetDateTime(10);
        g.ReviewedAt = r.IsDBNull(11) ? null : r.GetDateTime(11);
    }
}

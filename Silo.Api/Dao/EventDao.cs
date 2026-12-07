using System.Runtime.CompilerServices;
using System.Text;
using Npgsql;
using NpgsqlTypes;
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
        // The group is copied from the container (Logs pages of a group use it).
        // No row if the container is gone (e.g. deleted while a shell was open).
        await using NpgsqlCommand cmd = dataSource.CreateCommand("""
            INSERT INTO container_events (container_id, group_id, type, message)
            SELECT id, group_id, $2, $3 FROM containers WHERE id = $1
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = containerId });
        cmd.Parameters.Add(new NpgsqlParameter { Value = type });
        cmd.Parameters.Add(new NpgsqlParameter { Value = message });
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<EventPage> SearchAsync(EventQuery q)
    {
        int limit = Math.Clamp(q.Limit, 1, 200);
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync();
        string[]? hostIds = await FindHostsAsync(conn, q, CancellationToken.None);

        // The page. Newer pages and the last page are read oldest-first (so
        // the index gives the rows next to the cursor), then turned around.
        var filters = new Filters(q, hostIds);
        string cursor = "";
        bool ascending = q.After != null || q.Last;
        if (q.Before != null) cursor = $" AND e.id < {filters.Add(q.Before.Value)}";
        else if (q.After != null) cursor = $" AND e.id > {filters.Add(q.After.Value)}";
        string limitParam = filters.Add(limit + 1); // one more: is there another page?

        var items = new List<EventRow>();
        await using (NpgsqlCommand cmd = filters.Command(conn, $"""
            SELECT e.id, e.container_id, COALESCE(c.hostname, ''), e.type, e.message, e.created_at
            FROM container_events e
            LEFT JOIN containers c ON c.id = e.container_id
            WHERE {filters.Where}{cursor}
            ORDER BY e.id {(ascending ? "ASC" : "DESC")}
            LIMIT {limitParam}
            """))
        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) items.Add(ReadRow(reader));
        }
        bool more = items.Count > limit;
        if (more) items.RemoveAt(items.Count - 1);
        if (ascending) items.Reverse();

        // Total and position, in one pass over the matching rows.
        var counts = new Filters(q, hostIds);
        string first = counts.Add(items.Count > 0 ? items[0].Id : long.MaxValue);
        long total, newer;
        await using (NpgsqlCommand cmd = counts.Command(conn, $"""
            SELECT count(*), count(*) FILTER (WHERE e.id > {first})
            FROM container_events e
            WHERE {counts.Where}
            """))
        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync())
        {
            await reader.ReadAsync();
            total = reader.GetInt64(0);
            newer = reader.GetInt64(1);
        }

        return new EventPage
        {
            Items = items,
            Total = total,
            Offset = newer,
            HasNewer = newer > 0,
            HasOlder = newer + items.Count < total,
        };
    }

    public async IAsyncEnumerable<EventRow> StreamAsync(
        EventQuery q, [EnumeratorCancellation] CancellationToken token)
    {
        await using NpgsqlConnection conn = await dataSource.OpenConnectionAsync(token);
        var filters = new Filters(q, await FindHostsAsync(conn, q, token));
        await using NpgsqlCommand cmd = filters.Command(conn, $"""
            SELECT e.id, e.container_id, COALESCE(c.hostname, ''), e.type, e.message, e.created_at
            FROM container_events e
            LEFT JOIN containers c ON c.id = e.container_id
            WHERE {filters.Where}
            ORDER BY e.id DESC
            """);
        // SequentialAccess: rows are streamed from the server, never all in memory.
        await using NpgsqlDataReader reader =
            await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, token);
        while (await reader.ReadAsync(token))
        {
            yield return ReadRow(reader);
        }
    }

    public async Task<List<string>> GetTypesAsync()
    {
        await using NpgsqlCommand cmd = dataSource.CreateCommand(
            "SELECT DISTINCT type FROM container_events ORDER BY type");
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync();
        var list = new List<string>();
        while (await reader.ReadAsync()) list.Add(reader.GetString(0));
        return list;
    }

    /// <summary>Ids of the containers whose hostname contains the search text.</summary>
    private static async Task<string[]?> FindHostsAsync(NpgsqlConnection conn, EventQuery q, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(q.Search)) return null;
        await using var cmd = new NpgsqlCommand(q.GroupId == null
            ? "SELECT id FROM containers WHERE hostname ILIKE $1"
            : "SELECT id FROM containers WHERE hostname ILIKE $1 AND group_id = $2", conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = Filters.Like(q.Search) });
        if (q.GroupId != null) cmd.Parameters.Add(new NpgsqlParameter { Value = q.GroupId.Value });
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token);
        var ids = new List<string>();
        while (await reader.ReadAsync(token)) ids.Add(reader.GetString(0));
        return [.. ids];
    }

    // Columns in the order of the SELECTs above.
    private static EventRow ReadRow(NpgsqlDataReader r) => new()
    {
        Id = r.GetInt64(0),
        ContainerId = r.GetString(1),
        Hostname = r.GetString(2),
        Type = r.GetString(3),
        Message = r.GetString(4),
        CreatedAt = r.GetDateTime(5),
    };

    /// <summary>
    /// Builds the WHERE clause from the filters. Every value is a parameter
    /// ($1, $2...), never pasted into the SQL.
    /// </summary>
    private sealed class Filters
    {
        private readonly List<NpgsqlParameter> _params = [];
        public string Where { get; }

        public Filters(EventQuery q, string[]? hostIds)
        {
            var parts = new List<string> { "TRUE" };
            // The tenant: a member only ever sees their group's events.
            if (q.GroupId != null)
                parts.Add($"e.group_id = {Add(q.GroupId.Value)}");
            if (!string.IsNullOrWhiteSpace(q.ContainerId))
                parts.Add($"e.container_id = {Add(q.ContainerId.Trim())}");
            if (q.Types.Count > 0)
                parts.Add($"e.type = ANY({Add(q.Types.ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Text)})");
            if (q.From != null)
                parts.Add($"e.created_at >= {Add(q.From.Value.ToUniversalTime())}");
            if (q.To != null)
                parts.Add($"e.created_at < {Add(q.To.Value.ToUniversalTime())}");
            if (!string.IsNullOrWhiteSpace(q.Search))
            {
                // The message (trigram index), or a container whose hostname
                // matches. Those ids are looked up first (FindHostsAsync): as a
                // join, Postgres can't use the index and reads every event.
                string message = $"e.message ILIKE {Add(Like(q.Search))}";
                parts.Add(hostIds is { Length: > 0 }
                    ? $"({message} OR e.container_id = ANY({Add(hostIds, NpgsqlDbType.Array | NpgsqlDbType.Text)}))"
                    : message);
            }
            Where = string.Join(" AND ", parts);
        }

        public string Add(object value, NpgsqlDbType? type = null)
        {
            var p = new NpgsqlParameter { Value = value };
            if (type != null) p.NpgsqlDbType = type.Value;
            _params.Add(p);
            return $"${_params.Count}";
        }

        public NpgsqlCommand Command(NpgsqlConnection conn, string sql)
        {
            var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddRange(_params.ToArray());
            return cmd;
        }

        /// <summary>ILIKE pattern with the user's % and _ escaped, so they match themselves.</summary>
        public static string Like(string text)
        {
            var b = new StringBuilder("%");
            foreach (char ch in text.Trim())
            {
                if (ch is '%' or '_' or '\\') b.Append('\\');
                b.Append(ch);
            }
            return b.Append('%').ToString();
        }
    }
}

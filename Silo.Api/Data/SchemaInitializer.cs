using Npgsql;

namespace Silo.Api.Data;

/// <summary>Creates the tables at startup if they don't exist (Data/schema.sql).</summary>
public static class SchemaInitializer
{
    public static async Task ApplyAsync(NpgsqlDataSource dataSource)
    {
        string sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Data", "schema.sql"));
        await using NpgsqlCommand cmd = dataSource.CreateCommand(sql);
        await cmd.ExecuteNonQueryAsync();
    }
}

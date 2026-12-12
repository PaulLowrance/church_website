using Dapper;
using Npgsql;

namespace ChurchWebsite.Api.IntegrationTests.TestInfrastructure;

/// <summary>Small helper so tests can run raw SQL without repeating connection setup.</summary>
public static class RawSql
{
    public static async Task<T> QueryFirstAsync<T>(string connectionString, string sql, object? param = null)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.QueryFirstAsync<T>(sql, param);
    }

    public static async Task<int> ExecuteAsync(string connectionString, string sql, object? param = null)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteAsync(sql, param);
    }
}

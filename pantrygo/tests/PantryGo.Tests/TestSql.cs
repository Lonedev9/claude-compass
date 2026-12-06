using Microsoft.Data.SqlClient;

namespace PantryGo.Tests;

/// <summary>
/// Disposable SQL Server databases for the integration tests. Set the environment variable
/// <c>PANTRYGO_TEST_SQLSERVER</c> to a connection string for a SQL Server the tests may create and drop databases on
/// (for example a local Docker container; see docs/TESTING.md). Each test database is named <c>pgtest_*</c> and dropped
/// afterwards. Without the variable, database tests are reported as skipped (never silently passed).
/// </summary>
public static class TestSql
{
    public const string Variable = "PANTRYGO_TEST_SQLSERVER";
    public static string? Server => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } v ? v : null;
    public const string SkipReason = "SQL Server integration test: set " + Variable + " to a disposable SQL Server connection string.";

    /// <summary>Returns a connection string for a new, not yet created database name (EF migrations create it).</summary>
    public static string NewDatabase(string prefix = "t")
    {
        if (Server is null) throw new InvalidOperationException(SkipReason);
        var b = new SqlConnectionStringBuilder(Server)
        {
            InitialCatalog = $"pgtest_{prefix}_{Guid.NewGuid():N}"[..40],
            TrustServerCertificate = true,
            Pooling = true,
        };
        return b.ConnectionString;
    }

    public static async Task CreateEmptyAsync(string cs)
    {
        var name = new SqlConnectionStringBuilder(cs).InitialCatalog;
        await using var c = new SqlConnection(Master(cs));
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE [{name}]";
        await cmd.ExecuteNonQueryAsync();
    }

    public static string Master(string cs) => new SqlConnectionStringBuilder(cs) { InitialCatalog = "master", Pooling = false }.ConnectionString;

    public static void Drop(string cs) => DropAsync(cs).GetAwaiter().GetResult();

    public static async Task DropAsync(string cs)
    {
        var name = new SqlConnectionStringBuilder(cs).InitialCatalog;
        if (!name.StartsWith("pgtest_", StringComparison.Ordinal)) throw new InvalidOperationException("Refusing to drop " + name);
        SqlConnection.ClearAllPools();
        try
        {
            await using var c = new SqlConnection(Master(cs));
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
            await cmd.ExecuteNonQueryAsync();
        }
        catch (SqlException) { /* best effort: a leftover pgtest_ database is harmless */ }
    }

    public static async Task<object?> ScalarAsync(string cs, string sql, params (string Name, object Value)[] p)
    {
        await using var c = new SqlConnection(cs);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in p) cmd.Parameters.AddWithValue(n, v);
        return await cmd.ExecuteScalarAsync();
    }

    public static async Task ExecAsync(string cs, string sql)
    {
        await using var c = new SqlConnection(cs);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>A fact that needs SQL Server; skipped with a reason when <see cref="TestSql.Variable"/> is not set.</summary>
public sealed class DbFactAttribute : FactAttribute
{
    public DbFactAttribute() { if (TestSql.Server is null) Skip = TestSql.SkipReason; }
}

public sealed class DbTheoryAttribute : TheoryAttribute
{
    public DbTheoryAttribute() { if (TestSql.Server is null) Skip = TestSql.SkipReason; }
}

using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Infrastructure;

/// <summary>SQL Server connection settings: validation and a description that never contains credentials.</summary>
public static class DbSettings
{
    public const string ConnectionStringName = "PantryGo";

    /// <summary>Default SQL Server compatibility level EF Core generates SQL for (130 = SQL Server 2016 and later).</summary>
    public const int DefaultCompatibilityLevel = 130;

    /// <summary>Returns a problem description, or null when the connection string looks usable.</summary>
    public static string? Problem(string? cs)
    {
        if (string.IsNullOrWhiteSpace(cs))
            return "No database connection string is configured. Set ConnectionStrings:PantryGo in appsettings.Secrets.json "
                 + "(next to the app or at PANTRYGO_SECRETS_FILE) or in the environment variable ConnectionStrings__PantryGo. See docs/DEPLOY-MYASPNET.md.";
        SqlConnectionStringBuilder b;
        try { b = new SqlConnectionStringBuilder(cs); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            return "ConnectionStrings:PantryGo is not a valid SQL Server connection string (" + ex.GetType().Name + ").";
        }
        if (b.DataSource.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || b.DataSource == ":memory:")
            return "ConnectionStrings:PantryGo still points to a SQLite file. PantryGo now uses SQL Server; move the data with "
                 + "the transfer-sqlite command (docs/DATA-MIGRATION.md) and configure the SQL Server connection string.";
        if (string.IsNullOrWhiteSpace(b.InitialCatalog))
            return "ConnectionStrings:PantryGo must name the database (Database=… or Initial Catalog=…).";
        return null;
    }

    /// <summary>"server X, database Y, user Z" for logs and console output: never the password.</summary>
    public static string Describe(string? cs)
    {
        try
        {
            var b = new SqlConnectionStringBuilder(cs);
            var who = b.IntegratedSecurity ? "Windows authentication" : string.IsNullOrEmpty(b.UserID) ? "no user" : "user " + b.UserID;
            return $"SQL Server '{b.DataSource}', database '{b.InitialCatalog}', {who}";
        }
        catch (Exception) { return "(unreadable connection string)"; }
    }
}

/// <summary>Outcome of the startup database checks; when <see cref="Error"/> is set the site answers 503.</summary>
public sealed class DatabaseStatus
{
    public string? Error { get; set; }
    public string? ServerVersion { get; set; }
    public string? DatabaseCollation { get; set; }
    public int CompatibilityLevel { get; set; }
    public bool Ready => Error is null;
}

public static class DatabaseStartup
{
    /// <summary>
    /// Applies migrations (when enabled), makes sure the roles exist and records server facts. Never throws: a failure is
    /// recorded in <see cref="DatabaseStatus"/> and in &lt;DataDirectory&gt;/logs/startup-error.txt (no secrets) so that the
    /// site can show a clear 503 instead of an opaque HTTP 500.30 on hosts without access to the event log.
    /// </summary>
    public static async Task InitializeAsync(WebApplication app, string? connectionProblem, AppPaths paths)
    {
        var status = app.Services.GetRequiredService<DatabaseStatus>();
        var log = app.Logger;
        if (connectionProblem is not null) { Fail(status, paths, log, connectionProblem, null); return; }
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // Fail fast on a wrong password or unreachable server: EF Core's own existence check retries login failures for a minute.
            await ProbeAsync(db.Database.GetConnectionString()!, allowMissingDatabase: true, CancellationToken.None);
            if (app.Configuration.GetValue("PantryGo:AutoMigrate", true))
            {
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                if (pending.Count > 0)
                {
                    log.LogWarning("Applying {Count} database migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
                    await db.Database.MigrateAsync();
                }
            }
            else if ((await db.Database.GetPendingMigrationsAsync()).Any())
            {
                Fail(status, paths, log, "The database schema is out of date and PantryGo:AutoMigrate is false. Apply the migrations "
                    + "(see docs/DEPLOY-MYASPNET.md, 'Database schema') and restart the site.", null);
                return;
            }
            var facts = await db.Database.SqlQueryRaw<ServerFacts>(
                "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS Version, " +
                "CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128)) AS Collation, " +
                "CAST(compatibility_level AS int) AS CompatibilityLevel FROM sys.databases WHERE name = DB_NAME()").SingleAsync();
            (status.ServerVersion, status.DatabaseCollation, status.CompatibilityLevel) = (facts.Version, facts.Collation, facts.CompatibilityLevel);
            log.LogInformation("Database ready: SQL Server {Version}, collation {Collation}, compatibility level {Level}.", facts.Version, facts.Collation, facts.CompatibilityLevel);
            var wanted = app.Configuration.GetValue("PantryGo:SqlCompatibilityLevel", DbSettings.DefaultCompatibilityLevel);
            if (facts.CompatibilityLevel < wanted)
                log.LogWarning("Database compatibility level {Level} is below {Wanted}; set PantryGo:SqlCompatibilityLevel to {Level} or ask the host to raise it.", facts.CompatibilityLevel, wanted, facts.CompatibilityLevel);
            await RoleSeeder.EnsureRolesAsync(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>());
            if (!(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().GetUsersInRoleAsync(Roles.Admin)).Any())
                log.LogWarning("No administrator account exists yet. Create one from your own computer: 'PantryGo.Web create-admin' against this database (docs/DEPLOY-MYASPNET.md).");
            TryDelete(Path.Combine(paths.DataDirectory, "logs", "startup-error.txt"));
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or DbUpdateException or TimeoutException)
        {
            Fail(status, paths, log, "The database could not be prepared: " + Explain(ex), ex);
        }
    }

    /// <summary>A short explanation of a database error for logs and console output (never includes the connection string).</summary>
    public static string Explain(Exception ex)
    {
        var hint = ex is SqlException { Number: 18456 } ? " Login failed: check the user name and password in the connection string."
                 : ex is SqlException { Number: 4060 } ? " The database does not exist or the user cannot open it."
                 : ex is SqlException { Number: 262 or 2760 or 1088 or 229 or 1031 } ? " The database user lacks a permission (applying migrations needs db_owner or db_ddladmin)."
                 : ex is SqlException { Number: 53 or -2 or 258 or 10060 or 11001 or 40 or 2 } ? " The SQL Server could not be reached (server name, port, firewall, or remote connections not allowed)."
                 : "";
        return ex.GetType().Name + (ex is SqlException se ? $" {se.Number}" : "") + "." + hint;
    }

    /// <summary>
    /// Opens a plain connection with a short timeout and runs SELECT 1. Unlike EF Core's CanConnect/Exists, this does not
    /// retry login failures for a minute. With <paramref name="allowMissingDatabase"/>, "cannot open database" is not an
    /// error (EF migrations create the database when the login may do so, as on a developer machine).
    /// </summary>
    public static async Task ProbeAsync(string connectionString, bool allowMissingDatabase, CancellationToken ct)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        if (b.ConnectTimeout > 15) b.ConnectTimeout = 15;
        b.Pooling = false;
        try
        {
            await using var c = new SqlConnection(b.ConnectionString);
            await c.OpenAsync(ct);
            await using var cmd = new SqlCommand("SELECT 1", c) { CommandTimeout = 15 };
            await cmd.ExecuteScalarAsync(ct);
        }
        catch (SqlException ex) when (allowMissingDatabase && ex.Number == 4060) { }
    }

    private static void Fail(DatabaseStatus status, AppPaths paths, ILogger log, string message, Exception? ex)
    {
        status.Error = message;
        log.LogCritical(ex, "Startup: {Message}", message);
        try
        {
            var dir = Path.Combine(paths.DataDirectory, "logs");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "startup-error.txt"),
                $"{DateTime.UtcNow:u} {message}{Environment.NewLine}{(ex is null ? "" : ex.GetType().FullName + ": " + ex.Message)}{Environment.NewLine}");
        }
        catch (Exception) { /* the data folder may not be writable; the stdout log still has it */ }
    }

    private static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch (Exception) { } }

    public sealed class ServerFacts
    {
        public string Version { get; set; } = "";
        public string Collation { get; set; } = "";
        public int CompatibilityLevel { get; set; }
    }
}

/// <summary>Answers 503 for every request (except /healthz) when the database could not be prepared at startup.</summary>
public sealed class DatabaseUnavailableMiddleware(RequestDelegate next, DatabaseStatus status)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (status.Ready || ctx.Request.Path.StartsWithSegments("/healthz")) { await next(ctx); return; }
        ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync("PantryGo cannot reach its database. The administrator can find the reason in the site's "
            + "App_Data/logs/startup-error.txt file or the stdout log, then restart the site.");
    }
}

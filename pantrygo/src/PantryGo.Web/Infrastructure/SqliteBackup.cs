using Microsoft.Data.Sqlite;

namespace PantryGo.Web.Infrastructure;

/// <summary>
/// Consistent SQLite copies using SQLite's online backup API (never a raw file copy of a live database).
/// </summary>
public static class SqliteBackup
{
    /// <summary>Copies <paramref name="sourcePath"/> to a new file and runs <c>PRAGMA integrity_check</c> on the copy.</summary>
    /// <returns>The integrity_check result ("ok" when healthy).</returns>
    public static async Task<string> CopyToNewFileAsync(string sourcePath, string targetPath, bool singleFile = false, CancellationToken ct = default)
    {
        if (File.Exists(targetPath)) throw new IOException($"Refusing to overwrite existing file {targetPath}.");
        await using (var src = Open(sourcePath, readOnly: true))
        await using (var dst = Open(targetPath, readOnly: false))
        {
            await src.OpenAsync(ct);
            await dst.OpenAsync(ct);
            src.BackupDatabase(dst);
            if (singleFile) await ExecAsync(dst, "PRAGMA journal_mode=DELETE;", ct);
        }
        return await IntegrityCheckAsync(targetPath, ct);
    }

    /// <summary>
    /// Replaces the contents of <paramref name="targetPath"/> with <paramref name="sourcePath"/> through the backup API.
    /// SQLite performs this as one write transaction on the target, so readers see either the old or the new database.
    /// </summary>
    public static async Task CopyIntoAsync(string sourcePath, string targetPath, CancellationToken ct = default)
    {
        await using var src = Open(sourcePath, readOnly: true);
        await using var dst = Open(targetPath, readOnly: false);
        await src.OpenAsync(ct);
        await dst.OpenAsync(ct);
        await ExecAsync(dst, "PRAGMA busy_timeout=10000;", ct);
        src.BackupDatabase(dst);
    }

    public static async Task<string> IntegrityCheckAsync(string path, CancellationToken ct = default)
    {
        await using var c = Open(path, readOnly: true);
        await c.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        var lines = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct) && lines.Count < 5) lines.Add(r.GetString(0));
        return string.Join("; ", lines);
    }

    public static SqliteConnection Open(string path, bool readOnly) => new(new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        Pooling = false,
    }.ToString());

    private static async Task ExecAsync(SqliteConnection c, string sql, CancellationToken ct)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>
/// Puts the application into maintenance mode while a restore runs: new requests get 503, and the restore waits for
/// requests already in progress to finish before it touches the database. Per process; the IIS app pool must run a
/// single worker process (the default).
/// </summary>
public sealed class MaintenanceGate
{
    private int _inFlight;
    private string? _owner;
    private volatile string? _fatal;

    public bool IsActive => Volatile.Read(ref _owner) is not null || _fatal is not null;
    public string? Owner => Volatile.Read(ref _owner);
    /// <summary>Set when a restore failed and could not be rolled back: the app stays in maintenance until restarted.</summary>
    public string? Fatal => _fatal;
    public int InFlight => Volatile.Read(ref _inFlight);

    public bool TryBegin(string owner) => Interlocked.CompareExchange(ref _owner, owner, null) is null;
    public void End(string owner) => Interlocked.CompareExchange(ref _owner, null, owner);
    public void SetFatal(string message) => _fatal = message;

    internal void Enter() => Interlocked.Increment(ref _inFlight);
    internal void Leave() => Interlocked.Decrement(ref _inFlight);

    /// <summary>Waits until at most <paramref name="allowed"/> counted requests (normally just the caller) are running.</summary>
    public async Task<bool> WaitForIdleAsync(int allowed, TimeSpan timeout, CancellationToken ct = default)
    {
        var until = DateTime.UtcNow + timeout;
        while (InFlight > allowed)
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(50, ct);
        }
        return true;
    }
}

public sealed class MaintenanceMiddleware(RequestDelegate next, MaintenanceGate gate)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        // Long-lived SignalR connections do not touch the database and are not waited for.
        var counted = !ctx.Request.Path.StartsWithSegments("/hubs");
        if (counted) gate.Enter();
        try
        {
            // Checked after counting, so a restore that has started either sees this request or this request sees it.
            if (gate.IsActive && (gate.Fatal is not null || gate.Owner != ctx.TraceIdentifier))
            {
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                ctx.Response.Headers.RetryAfter = "30";
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync(gate.Fatal is not null
                    ? "PantryGo is in maintenance mode after a failed restore. An administrator must follow the offline restore procedure in OPERATIONS.md and restart the site."
                    : "PantryGo is being restored from a backup. Please try again in a minute.");
                return;
            }
            await next(ctx);
        }
        finally { if (counted) gate.Leave(); }
    }
}

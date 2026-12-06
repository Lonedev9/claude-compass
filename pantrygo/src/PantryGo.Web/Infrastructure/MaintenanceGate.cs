namespace PantryGo.Web.Infrastructure;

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
                    ? "PantryGo is in maintenance mode after a failed restore. An administrator must check the database (see OPERATIONS.md, 'Recovery') and restart the site."
                    : "PantryGo is being restored from a backup. Please try again in a minute.");
                return;
            }
            await next(ctx);
        }
        finally { if (counted) gate.Leave(); }
    }
}

using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;

namespace PantryGo.Web.Infrastructure;

/// <summary>
/// SQL Server only accepts explicit values in IDENTITY columns while IDENTITY_INSERT is ON for that table (one table per
/// session at a time). Imports that keep the Dataverse auto-number IDs (which are printed in QR codes) use this.
/// Requires ALTER permission on the table (db_owner or db_ddladmin). An explicit value above the current identity value
/// moves the identity forward, so later rows created in the app never collide with imported IDs.
/// </summary>
public static class SqlIdentity
{
    public static string QuotedTable(AppDbContext db, Type entity)
    {
        var type = db.Model.FindEntityType(entity) ?? throw new InvalidOperationException($"{entity.Name} is not mapped.");
        var schema = type.GetSchema() ?? "dbo";
        return $"[{schema.Replace("]", "]]")}].[{type.GetTableName()!.Replace("]", "]]")}]";
    }

    /// <summary>Saves pending changes; when <paramref name="explicitIds"/> is true, with IDENTITY_INSERT ON for <paramref name="entity"/>'s table.
    /// Must run inside a transaction (or with the connection held open) so both statements use the same session.</summary>
    public static async Task SaveAsync(AppDbContext db, Type entity, bool explicitIds, CancellationToken ct = default)
    {
        if (!explicitIds) { await db.SaveChangesAsync(ct); return; }
        var table = QuotedTable(db, entity);
#pragma warning disable EF1002 // table name comes from the EF model, not from user input
        await db.Database.ExecuteSqlRawAsync($"SET IDENTITY_INSERT {table} ON;", ct);
        try { await db.SaveChangesAsync(ct); }
        finally { await db.Database.ExecuteSqlRawAsync($"SET IDENTITY_INSERT {table} OFF;", CancellationToken.None); }
#pragma warning restore EF1002
    }
}

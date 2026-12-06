using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using PantryGo.Web.Data;

namespace PantryGo.Web.Services;

public sealed record SnapshotColumn(string Name, Type ProviderType, bool Nullable, int? MaxLength, bool IsIdentity);
public sealed record SnapshotForeignKey(string[] Columns, string PrincipalTable, string[] PrincipalColumns);

/// <summary>A table of the PantryGo schema as the EF model describes it (column order, types, keys, relationships).</summary>
public sealed record SnapshotTable(string Name, string Schema, IReadOnlyList<SnapshotColumn> Columns, IReadOnlyList<string> KeyColumns,
    IReadOnlyList<SnapshotForeignKey> ForeignKeys)
{
    public string Quoted => $"[{Schema}].[{Name}]";
    public bool HasIdentity => Columns.Any(c => c.IsIdentity);
    public int IndexOf(string column) => Columns.ToList().FindIndex(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The application's tables in dependency order (principals first), derived from the EF model, so backup, restore and
/// the SQLite transfer always follow the current schema. The Data Protection key table is deliberately excluded:
/// backups never contain the keys and a restore keeps the target's keys (see docs/OPERATIONS.md).
/// </summary>
public static class SnapshotSchema
{
    public const string KeyTable = "DataProtectionKeys";
    public static readonly string[] OrderTables = ["Orders", "OrderItems", "OrderItemModifiers"];

    public static IReadOnlyList<SnapshotTable> Tables(AppDbContext db)
    {
        var tables = new List<SnapshotTable>();
        foreach (var et in db.Model.GetEntityTypes().Where(e => e.GetTableName() is not null && !e.IsOwned()))
        {
            var name = et.GetTableName()!;
            if (name == KeyTable) continue;
            var store = StoreObjectIdentifier.Table(name, et.GetSchema());
            var cols = et.GetProperties().Select(p =>
            {
                var t = p.GetTypeMapping().Converter?.ProviderClrType ?? p.ClrType;
                return new SnapshotColumn(p.GetColumnName(store)!, Nullable.GetUnderlyingType(t) ?? t, p.IsColumnNullable(store), p.GetMaxLength(),
                    p.ValueGenerated == ValueGenerated.OnAdd && Microsoft.EntityFrameworkCore.SqlServerPropertyExtensions.GetValueGenerationStrategy(p) == Microsoft.EntityFrameworkCore.Metadata.SqlServerValueGenerationStrategy.IdentityColumn);
            }).ToList();
            var keys = et.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName(store)!).ToList();
            var fks = et.GetForeignKeys().Select(f => new SnapshotForeignKey(
                f.Properties.Select(p => p.GetColumnName(store)!).ToArray(), f.PrincipalEntityType.GetTableName()!,
                f.PrincipalKey.Properties.Select(p => p.GetColumnName(StoreObjectIdentifier.Table(f.PrincipalEntityType.GetTableName()!, f.PrincipalEntityType.GetSchema()))!).ToArray())).ToList();
            tables.Add(new SnapshotTable(name, et.GetSchema() ?? "dbo", cols, keys, fks));
        }
        // Topological order: a table comes after every table it references.
        var ordered = new List<SnapshotTable>();
        var done = new HashSet<string>();
        while (ordered.Count < tables.Count)
        {
            var next = tables.Where(t => !done.Contains(t.Name) && t.ForeignKeys.All(f => f.PrincipalTable == t.Name || done.Contains(f.PrincipalTable)))
                .OrderBy(t => t.Name, StringComparer.Ordinal).FirstOrDefault()
                ?? throw new InvalidOperationException("Circular table dependencies in the model.");
            ordered.Add(next);
            done.Add(next.Name);
        }
        return ordered;
    }
}

/// <summary>Rows of one source table: its column names and raw values (converted later to the target column types).</summary>
public interface ISnapshotSource : IDisposable
{
    string Description { get; }
    bool HasTable(string table);
    IReadOnlyList<string> Columns(string table);
    IEnumerable<object?[]> Rows(string table);
}

/// <summary>Reads a legacy PantryGo SQLite database (read-only, one read transaction so all tables are from the same moment).</summary>
public sealed class SqliteSnapshotSource : ISnapshotSource
{
    private readonly SqliteConnection _c;
    private readonly SqliteTransaction _tx;
    private readonly HashSet<string> _tables = new(StringComparer.OrdinalIgnoreCase);

    public SqliteSnapshotSource(string path, string description)
    {
        Description = description;
        _c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        _c.Open();
        _tx = _c.BeginTransaction(deferred: true);
        using var cmd = _c.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
        using var r = cmd.ExecuteReader();
        while (r.Read()) _tables.Add(r.GetString(0));
    }

    public string Description { get; }
    public bool HasTable(string table) => _tables.Contains(table);

    public IReadOnlyList<string> Columns(string table)
    {
        using var cmd = _c.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = $"SELECT name FROM pragma_table_info('{table.Replace("'", "''")}')";
        var list = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public IEnumerable<object?[]> Rows(string table)
    {
        using var cmd = _c.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = $"SELECT * FROM \"{table.Replace("\"", "\"\"")}\"";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var row = new object?[r.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = r.IsDBNull(i) ? null : r.GetValue(i);
            yield return row;
        }
    }

    public IReadOnlyList<string> AppliedMigrations()
    {
        if (!_tables.Contains("__EFMigrationsHistory")) return [];
        using var cmd = _c.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId";
        var list = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public string IntegrityCheck()
    {
        using var cmd = _c.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = "PRAGMA integrity_check";
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
    }

    public void Dispose()
    {
        _tx.Dispose();
        _c.Dispose();
        SqliteConnection.ClearPool(_c);
    }
}

/// <summary>Reads table files of a PantryGo backup ZIP (format 2): data/&lt;Table&gt;.json = {"columns":[...],"rows":[[...],...]}.</summary>
public sealed class JsonSnapshotSource(string description, IReadOnlyDictionary<string, JsonDocument> tables) : ISnapshotSource
{
    public string Description { get; } = description;
    public bool HasTable(string table) => tables.ContainsKey(table);
    public IReadOnlyList<string> Columns(string table) =>
        tables[table].RootElement.GetProperty("columns").EnumerateArray().Select(c => c.GetString() ?? "").ToList();
    public IEnumerable<object?[]> Rows(string table) =>
        tables[table].RootElement.GetProperty("rows").EnumerateArray().Select(r => r.EnumerateArray().Select(v => (object?)v).ToArray());
    public void Dispose() { foreach (var d in tables.Values) d.Dispose(); }
}

/// <summary>Converts source values (SQLite storage classes or JSON) to the provider type of the target column.</summary>
public static class SnapshotValues
{
    public static object? ToProvider(object? raw, Type target)
    {
        if (raw is null or DBNull) return null;
        if (raw is JsonElement j) return FromJson(j, target);
        if (target == typeof(string)) return raw as string ?? Convert.ToString(raw, CultureInfo.InvariantCulture);
        if (target == typeof(byte[])) return raw as byte[] ?? throw new FormatException("expected binary data");
        if (target == typeof(bool)) return raw switch { long l => l != 0, bool b => b, string s => s is "1" or "true" or "True", _ => throw new FormatException("expected true/false") };
        if (target == typeof(DateTime)) return raw switch
        {
            DateTime d => d,
            string s => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            _ => throw new FormatException("expected a date"),
        };
        if (target == typeof(DateTimeOffset)) return raw switch
        {
            DateTimeOffset d => d,
            string s => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture),
            _ => throw new FormatException("expected a date and offset"),
        };
        if (target == typeof(Guid)) return raw is string g ? Guid.Parse(g) : raw is byte[] gb ? new Guid(gb) : throw new FormatException("expected a GUID");
        if (target == typeof(decimal)) return raw is string ds ? decimal.Parse(ds, NumberStyles.Float, CultureInfo.InvariantCulture) : Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
        if (target == typeof(int) || target == typeof(long) || target == typeof(short) || target == typeof(byte) || target == typeof(double) || target == typeof(float))
            return Convert.ChangeType(raw, target, CultureInfo.InvariantCulture);
        throw new FormatException($"unsupported column type {target.Name}");
    }

    private static object? FromJson(JsonElement j, Type target)
    {
        if (j.ValueKind == JsonValueKind.Null) return null;
        if (target == typeof(string)) return j.ValueKind == JsonValueKind.String ? j.GetString() : throw new FormatException("expected text");
        if (target == typeof(int)) return j.GetInt32();
        if (target == typeof(long)) return j.GetInt64();
        if (target == typeof(short)) return j.GetInt16();
        if (target == typeof(byte)) return j.GetByte();
        if (target == typeof(bool)) return j.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new FormatException("expected true/false") };
        if (target == typeof(double)) return j.GetDouble();
        if (target == typeof(float)) return j.GetSingle();
        if (target == typeof(decimal)) return j.GetDecimal();
        if (target == typeof(byte[])) return j.GetBytesFromBase64();
        if (target == typeof(Guid)) return j.GetGuid();
        if (target == typeof(DateTime)) return DateTime.Parse(j.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        if (target == typeof(DateTimeOffset)) return DateTimeOffset.Parse(j.GetString()!, CultureInfo.InvariantCulture);
        throw new FormatException($"unsupported column type {target.Name}");
    }

    public static void Write(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null or DBNull: w.WriteNullValue(); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case int i: w.WriteNumberValue(i); break;
            case long l: w.WriteNumberValue(l); break;
            case short sh: w.WriteNumberValue(sh); break;
            case byte by: w.WriteNumberValue(by); break;
            case decimal m: w.WriteNumberValue(m); break;
            case double d: w.WriteNumberValue(d); break;
            case float f: w.WriteNumberValue(f); break;
            case byte[] bytes: w.WriteBase64StringValue(bytes); break;
            case Guid g: w.WriteStringValue(g); break;
            case DateTime dt: w.WriteStringValue(dt.ToString("O", CultureInfo.InvariantCulture)); break;
            case DateTimeOffset dto: w.WriteStringValue(dto.ToString("O", CultureInfo.InvariantCulture)); break;
            default: throw new NotSupportedException($"Cannot write a {v.GetType().Name} value.");
        }
    }
}

/// <summary>Rows loaded from a source, converted to the target tables' column order and types, plus every problem found.</summary>
public sealed class LoadedSnapshot
{
    public Dictionary<string, List<object?[]>> Rows { get; } = new(StringComparer.Ordinal);
    public List<string> Errors { get; } = [];
    public List<string> Notes { get; } = [];
    public Dictionary<string, long> Counts => Rows.ToDictionary(kv => kv.Key, kv => (long)kv.Value.Count);

    /// <summary>Reads every table of <paramref name="tables"/> from the source, converts and validates values, then checks relationships.</summary>
    public static LoadedSnapshot Load(ISnapshotSource source, IReadOnlyList<SnapshotTable> tables, bool includeOrders, int maxErrors = 50)
    {
        var s = new LoadedSnapshot();
        void Error(string e) { if (s.Errors.Count < maxErrors) s.Errors.Add(e); else if (s.Errors.Count == maxErrors) s.Errors.Add("… more errors not shown."); }
        foreach (var t in tables)
        {
            var rows = s.Rows[t.Name] = [];
            if (!includeOrders && SnapshotSchema.OrderTables.Contains(t.Name)) continue;
            if (!source.HasTable(t.Name))
            {
                s.Notes.Add($"{t.Name}: not in the source; left empty.");
                continue;
            }
            var srcCols = source.Columns(t.Name);
            var unknown = srcCols.Where(c => t.IndexOf(c) < 0).ToList();
            if (unknown.Count > 0) { Error($"{t.Name}: the source has columns this version does not know ({string.Join(", ", unknown)}); it was made by a newer version."); continue; }
            var missing = t.Columns.Where(c => !c.Nullable && !srcCols.Contains(c.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            if (missing.Count > 0) { Error($"{t.Name}: required column(s) missing from the source: {string.Join(", ", missing.Select(c => c.Name))}."); continue; }
            var map = srcCols.Select(t.IndexOf).ToArray();
            var n = 0;
            foreach (var raw in source.Rows(t.Name))
            {
                n++;
                if (raw.Length != map.Length) { Error($"{t.Name} row {n}: expected {map.Length} values, found {raw.Length}."); continue; }
                var row = new object?[t.Columns.Count];
                var ok = true;
                for (var i = 0; i < map.Length; i++)
                {
                    var col = t.Columns[map[i]];
                    try { row[map[i]] = SnapshotValues.ToProvider(raw[i], col.ProviderType); }
                    catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or InvalidOperationException or KeyNotFoundException)
                    {
                        Error($"{t.Name} row {n}, {col.Name}: invalid value ({ex.Message})."); ok = false;
                    }
                }
                for (var c = 0; c < row.Length && ok; c++)
                {
                    var col = t.Columns[c];
                    if (row[c] is null && !col.Nullable) { Error($"{t.Name} row {n}: {col.Name} is empty but required."); ok = false; }
                    else if (col.MaxLength is int max && row[c] is string str && str.Length > max) { Error($"{t.Name} row {n}: {col.Name} is longer than {max} characters (SQL Server enforces the limit)."); ok = false; }
                    else if (col.MaxLength is int maxB && row[c] is byte[] bin && bin.Length > maxB) { Error($"{t.Name} row {n}: {col.Name} is larger than {maxB} bytes."); ok = false; }
                }
                if (ok) rows.Add(row);
            }
            // Primary keys must be unique.
            var keyIdx = t.KeyColumns.Select(t.IndexOf).ToArray();
            var dup = rows.GroupBy(r => Key(r, keyIdx)).FirstOrDefault(g => g.Count() > 1);
            if (dup is not null) Error($"{t.Name}: duplicate key {dup.Key}.");
        }
        // Relationships: every foreign key must point to a row that is in the snapshot.
        foreach (var t in tables)
        foreach (var fk in t.ForeignKeys)
        {
            var principal = tables.First(x => x.Name == fk.PrincipalTable);
            var pIdx = fk.PrincipalColumns.Select(principal.IndexOf).ToArray();
            var keys = s.Rows[principal.Name].Select(r => Key(r, pIdx)).ToHashSet();
            var dIdx = fk.Columns.Select(t.IndexOf).ToArray();
            var broken = s.Rows[t.Name].Where(r => dIdx.All(i => r[i] is not null) && !keys.Contains(Key(r, dIdx))).ToList();
            if (broken.Count > 0)
                Error($"{t.Name}: {broken.Count} row(s) refer to a missing {principal.Name} ({string.Join(", ", fk.Columns)} = {Key(broken[0], dIdx)}).");
        }
        return s;
    }

    private static string Key(object?[] row, int[] idx) => string.Join("|", idx.Select(i => Convert.ToString(row[i], CultureInfo.InvariantCulture)));
}

/// <summary>Reads and writes the live SQL Server tables with plain ADO.NET (bulk copy keeps the IDs).</summary>
public static class SqlServerSnapshot
{
    /// <summary>Opens a transaction that sees one consistent state of all tables: SNAPSHOT if the database allows it
    /// (no blocking), otherwise SERIALIZABLE (writers wait for the few seconds a backup takes).</summary>
    public static async Task<SqlTransaction> BeginConsistentReadAsync(SqlConnection c, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT snapshot_isolation_state FROM sys.databases WHERE name = DB_NAME()", c);
        var snapshot = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) == 1;
        return (SqlTransaction)await c.BeginTransactionAsync(snapshot ? IsolationLevel.Snapshot : IsolationLevel.Serializable, ct);
    }

    public static async Task<List<object?[]>> ReadAsync(SqlConnection c, SqlTransaction tx, SnapshotTable t, CancellationToken ct)
    {
        var sql = $"SELECT {string.Join(", ", t.Columns.Select(x => $"[{x.Name}]"))} FROM {t.Quoted} ORDER BY {string.Join(", ", t.KeyColumns.Select(k => $"[{k}]"))}";
        await using var cmd = new SqlCommand(sql, c, tx) { CommandTimeout = 600 };
        await using var r = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
        var rows = new List<object?[]>();
        while (await r.ReadAsync(ct))
        {
            var row = new object?[t.Columns.Count];
            for (var i = 0; i < row.Length; i++) row[i] = await r.IsDBNullAsync(i, ct) ? null : r.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    public static async Task<Dictionary<string, long>> CountsAsync(SqlConnection c, SqlTransaction? tx, IEnumerable<SnapshotTable> tables, CancellationToken ct)
    {
        var d = new Dictionary<string, long>();
        foreach (var t in tables)
        {
            await using var cmd = new SqlCommand($"SELECT COUNT_BIG(*) FROM {t.Quoted}", c, tx);
            d[t.Name] = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }
        return d;
    }

    /// <summary>Tables for which the connected user lacks a permission the restore needs (DELETE, INSERT, and ALTER to keep IDs).</summary>
    public static async Task<List<string>> MissingPermissionsAsync(SqlConnection c, IEnumerable<SnapshotTable> tables, CancellationToken ct)
    {
        var missing = new List<string>();
        foreach (var t in tables)
        foreach (var perm in t.HasIdentity ? new[] { "SELECT", "INSERT", "DELETE", "ALTER" } : ["SELECT", "INSERT", "DELETE"])
        {
            await using var cmd = new SqlCommand("SELECT HAS_PERMS_BY_NAME(@t, 'OBJECT', @p)", c);
            cmd.Parameters.AddWithValue("@t", $"{t.Schema}.{t.Name}");
            cmd.Parameters.AddWithValue("@p", perm);
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 0, CultureInfo.InvariantCulture) != 1) missing.Add($"{perm} on {t.Name}");
        }
        return missing;
    }

    /// <summary>
    /// Replaces the contents of all <paramref name="tables"/> with <paramref name="data"/> inside <paramref name="tx"/>:
    /// deletes dependants first, then bulk-inserts principals first, keeping IDs and checking constraints.
    /// </summary>
    public static async Task ReplaceAsync(SqlConnection c, SqlTransaction tx, IReadOnlyList<SnapshotTable> tables, LoadedSnapshot data,
        Func<string, Task> step, CancellationToken ct)
    {
        foreach (var t in tables.Reverse())
        {
            await using var del = new SqlCommand($"DELETE FROM {t.Quoted}", c, tx) { CommandTimeout = 600 };
            await del.ExecuteNonQueryAsync(ct);
        }
        await step("after-delete");
        foreach (var t in tables)
        {
            var rows = data.Rows[t.Name];
            if (rows.Count == 0) continue;
            using var dt = new DataTable(t.Name);
            foreach (var col in t.Columns) dt.Columns.Add(new DataColumn(col.Name, col.ProviderType) { AllowDBNull = true });
            foreach (var r in rows) dt.Rows.Add(r.Select(v => v ?? DBNull.Value).ToArray());
            using var bulk = new SqlBulkCopy(c, SqlBulkCopyOptions.KeepIdentity | SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.KeepNulls, tx)
            {
                DestinationTableName = t.Quoted, BulkCopyTimeout = 600, BatchSize = 2000,
            };
            foreach (var col in t.Columns) bulk.ColumnMappings.Add(col.Name, col.Name);
            await bulk.WriteToServerAsync(dt, ct);
            await step("after-table:" + t.Name);
        }
    }
}

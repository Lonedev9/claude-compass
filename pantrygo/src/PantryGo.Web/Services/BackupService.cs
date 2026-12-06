using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PantryGo.Web.Data;
using PantryGo.Web.Infrastructure;

namespace PantryGo.Web.Services;

public sealed class BackupTableEntry
{
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
    public long Rows { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class BackupManifest
{
    public string Format { get; set; } = BackupService.FormatName;
    /// <summary>1 = SQLite database file (versions before SQL Server); 2 = one JSON file per table (SQL Server).</summary>
    public int FormatVersion { get; set; } = 2;
    public string? Provider { get; set; } = "SqlServer";
    public string? AppVersion { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }
    public List<string> Migrations { get; set; } = [];
    public Dictionary<string, long> Counts { get; set; } = [];
    public List<BackupTableEntry> Tables { get; set; } = [];
    public bool IncludesDataProtectionKeys { get; set; }
    public bool IncludesOrders { get; set; } = true;
    // Format 1 (SQLite) only.
    public string? Database { get; set; }
    public long DatabaseBytes { get; set; }
    public string? DatabaseSha256 { get; set; }
    public string Notes { get; set; } = "Logical copy of all PantryGo data: users and password hashes, roles, locations, menu and menu images, branded QR images, orders and settings, with their IDs. Data Protection keys are not included.";
}

/// <summary>What a backup would replace, shown to the administrator before a restore.</summary>
public sealed class RestoreInspection
{
    public string? Token { get; set; }
    public string Source { get; set; } = "";
    public string Kind { get; set; } = "";
    public BackupManifest? Manifest { get; set; }
    public List<string> Errors { get; } = [];
    public List<string> Notes { get; } = [];
    public Dictionary<string, long> BackupCounts { get; set; } = [];
    public Dictionary<string, long> CurrentCounts { get; set; } = [];
    public List<string> PendingMigrations { get; set; } = [];
    public long DatabaseBytes { get; set; }
    public bool IsValid => Errors.Count == 0 && Token is not null;
}

/// <param name="CanBackupDatabase">The user may run BACKUP DATABASE. Even then the .bak file is written on the SQL Server
/// machine and cannot be downloaded from shared hosting; use the hosting control panel for full database backups.</param>
public sealed record BackupCapabilities(bool DataFolderWritable, IReadOnlyList<string> MissingRestorePermissions, bool CanBackupDatabase,
    bool CanAlterSchema, bool SnapshotIsolation, bool IsDbOwner)
{
    public bool CanRestore => DataFolderWritable && MissingRestorePermissions.Count == 0;
}

public sealed record RestoreResult(bool Success, string Message, string? PreRestoreBackup);

/// <summary>Test seam: lets tests inject a failure in the middle of a restore to prove the rollback.</summary>
public class RestoreHooks
{
    public Func<string, Task>? OnStep { get; set; }
    internal Task StepAsync(string step) => OnStep?.Invoke(step) ?? Task.CompletedTask;
}

/// <summary>
/// Application-level (logical) backups of the SQL Server database and validated restores.
/// <para>A backup is a ZIP with <c>manifest.json</c> and one <c>data/&lt;Table&gt;.json</c> per table, read inside one
/// SNAPSHOT or SERIALIZABLE transaction, so all tables come from the same moment. It needs only SELECT permission and
/// therefore works on shared hosting, where <c>BACKUP DATABASE</c> files cannot be downloaded.</para>
/// <para>A restore validates everything first, then, behind the <see cref="MaintenanceGate"/>, saves a pre-restore
/// backup and replaces all tables in ONE SQL Server transaction (delete + bulk insert keeping IDs, constraints
/// checked). Any failure rolls the transaction back, so the database is never left half-restored. Legacy SQLite backup
/// ZIPs (format 1) are accepted too; that is also how SQLite data is moved to SQL Server.</para>
/// </summary>
public partial class BackupService(
    AppDbContext db, AppPaths paths, MaintenanceGate gate, RestoreHooks hooks,
    IOptions<PantryGoOptions> options, TimeProvider clock, ILogger<BackupService> log)
{
    public const string FormatName = "pantrygo-backup";
    public const string ManifestEntry = "manifest.json";
    public const string LegacyDbEntry = "pantrygo.db";

    /// <summary>Migrations of the SQLite versions of PantryGo; a format-1 backup must only contain these.</summary>
    public static readonly string[] LegacySqliteMigrations = ["20261203173720_InitialCreate", "20261204160056_BrandedQrImages"];

    /// <summary>Counted for the "what will be replaced" summary.</summary>
    public static readonly (string Table, string Label)[] CountedTables =
    [
        ("AspNetUsers", "User accounts"), ("Buildings", "Buildings"), ("Floors", "Floors"), ("Pantries", "Pantries"), ("Rooms", "Rooms / locations"),
        ("Seats", "Seats"), ("MenuCategories", "Menu categories"), ("MenuItems", "Menu items"), ("MenuItemImages", "Menu images"),
        ("LocationQrImages", "Branded QR images"), ("Orders", "Orders"),
    ];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly JsonDocumentOptions DocOptions = new() { MaxDepth = 16 };

    public long MaxUploadBytes => options.Value.MaxBackupUploadMegabytes * 1024L * 1024L;
    public long MaxDataBytes => MaxUploadBytes * 8;
    public IReadOnlyList<SnapshotTable> Tables => _tables ??= SnapshotSchema.Tables(db);
    private IReadOnlyList<SnapshotTable>? _tables;
    private string ConnectionString => db.Database.GetConnectionString()!;
    private IReadOnlyList<string> KnownMigrations => db.Database.GetMigrations().ToList();
    private static string? AppVersion => typeof(BackupService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0];
    private string Ts() => clock.GetUtcNow().ToString("yyyyMMdd-HHmmss");

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var c = new SqlConnection(ConnectionString);
        await c.OpenAsync(ct);
        return c;
    }

    // ------------------------------------------------------------------ backup

    /// <summary>Writes a backup ZIP of the live database to <paramref name="output"/> (a seekable or forward-only stream).</summary>
    public async Task<BackupManifest> WriteBackupZipAsync(Stream output, string? createdBy, CancellationToken ct = default)
    {
        var manifest = new BackupManifest { AppVersion = AppVersion, CreatedUtc = clock.GetUtcNow().UtcDateTime, CreatedBy = createdBy };
        await using var c = await OpenAsync(ct);
        await using (var hist = new SqlCommand("SELECT MigrationId FROM [__EFMigrationsHistory] ORDER BY MigrationId", c))
        await using (var r = await hist.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) manifest.Migrations.Add(r.GetString(0));

        await using var tx = await SqlServerSnapshot.BeginConsistentReadAsync(c, ct);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var t in Tables)
            {
                var rows = await SqlServerSnapshot.ReadAsync(c, tx, t, ct);
                var entry = new BackupTableEntry { Name = t.Name, File = $"data/{t.Name}.json", Rows = rows.Count };
                await using (var es = zip.CreateEntry(entry.File, CompressionLevel.Optimal).Open())
                await using (var hs = new HashingStream(es))
                {
                    await using (var w = new Utf8JsonWriter(hs))
                    {
                        w.WriteStartObject();
                        w.WriteString("table", t.Name);
                        w.WriteStartArray("columns");
                        foreach (var col in t.Columns) w.WriteStringValue(col.Name);
                        w.WriteEndArray();
                        w.WriteStartArray("rows");
                        foreach (var row in rows)
                        {
                            w.WriteStartArray();
                            foreach (var v in row) SnapshotValues.Write(w, v);
                            w.WriteEndArray();
                            if (w.BytesPending > 1 << 20) await w.FlushAsync(ct);
                        }
                        w.WriteEndArray();
                        w.WriteEndObject();
                    }
                    entry.Sha256 = hs.HashHex();
                }
                manifest.Tables.Add(entry);
                manifest.Counts[t.Name] = rows.Count;
            }
            await tx.CommitAsync(ct);
            await using var m = zip.CreateEntry(ManifestEntry, CompressionLevel.Optimal).Open();
            await JsonSerializer.SerializeAsync(m, manifest, Json, ct);
        }
        return manifest;
    }

    /// <summary>Writes a backup ZIP into the server's backups folder and returns its path.</summary>
    public async Task<string> SaveServerBackupAsync(string prefix, string? createdBy, CancellationToken ct = default)
    {
        // Written under a temporary name and renamed when complete, so an interrupted backup never appears in the list.
        var stamp = Ts();
        var path = Path.Combine(paths.Backups, $"{prefix}-{stamp}.zip");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(paths.Backups, $"{prefix}-{stamp}-{n}.zip"); // several in one second
        var partial = path + ".partial";
        try
        {
            await using (var f = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await WriteBackupZipAsync(f, createdBy, ct);
            File.Move(partial, path);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
        return path;
    }

    /// <summary>Backups in the server's backups folder (scheduled, CLI, or taken automatically before a restore).</summary>
    public IReadOnlyList<FileInfo> ServerBackups()
    {
        try
        {
            return new DirectoryInfo(paths.Backups).EnumerateFiles("*.zip").Where(f => ServerBackupName().IsMatch(f.Name))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(50).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public FileInfo? FindServerBackup(string? name) =>
        name is not null && ServerBackupName().IsMatch(name) && File.Exists(Path.Combine(paths.Backups, name)) ? new FileInfo(Path.Combine(paths.Backups, name)) : null;

    [GeneratedRegex(@"^(pantrygo|pre-restore|pantrygo-backup)-[0-9]{8}-[0-9]{6}(-[0-9]{1,3})?\.zip$")]
    private static partial Regex ServerBackupName();

    [GeneratedRegex(@"^data/[A-Za-z0-9_]{1,128}\.json$")]
    private static partial Regex DataEntryName();

    // ------------------------------------------------------------------ inspect

    private string StagedZip(string token) => Path.Combine(paths.Staging, $"restore-{token}.zip");
    private string StagedSource(string token) => Path.Combine(paths.Staging, $"restore-{token}.src");

    /// <summary>Validates an uploaded backup ZIP and stages it for a restore. Never changes the database.</summary>
    public async Task<RestoreInspection> InspectZipAsync(Stream upload, string? fileName, CancellationToken ct = default)
    {
        paths.CleanStaging(TimeSpan.FromHours(2));
        var result = new RestoreInspection { Source = BrandedQrService.SafeFileName(fileName) ?? "upload" };
        var token = AppPaths.NewToken();
        try
        {
            await using (var f = File.Create(StagedZip(token)))
            {
                if (!await CopyLimitedAsync(upload, f, MaxUploadBytes, ct))
                {
                    result.Errors.Add($"The file is larger than the {options.Value.MaxBackupUploadMegabytes} MB limit.");
                    return result;
                }
            }
            await File.WriteAllTextAsync(StagedSource(token), result.Source, ct);
            await InspectStagedAsync(token, result, includeOrders: true, ct);
            return result;
        }
        finally { if (!result.IsValid) DeleteStaged(token); }
    }

    /// <summary>Stages one of the server's own backup files for a restore (for example to undo a restore).</summary>
    public async Task<RestoreInspection> InspectServerBackupAsync(string name, CancellationToken ct = default)
    {
        var file = FindServerBackup(name);
        if (file is null) { var r = new RestoreInspection { Source = name }; r.Errors.Add("That server backup does not exist."); return r; }
        await using var s = file.OpenRead();
        return await InspectZipAsync(s, file.Name, ct);
    }

    /// <summary>Re-validates a staged restore (for the confirmation step); null if it expired.</summary>
    public async Task<RestoreInspection?> GetStagedAsync(string? token, CancellationToken ct = default)
    {
        if (!AppPaths.IsToken(token) || !File.Exists(StagedZip(token!))) return null;
        var result = new RestoreInspection { Source = File.Exists(StagedSource(token!)) ? await File.ReadAllTextAsync(StagedSource(token!), ct) : "uploaded backup" };
        await InspectStagedAsync(token!, result, includeOrders: true, ct);
        return result;
    }

    private async Task<LoadedSnapshot?> InspectStagedAsync(string token, RestoreInspection result, bool includeOrders, CancellationToken ct)
    {
        result.DatabaseBytes = new FileInfo(StagedZip(token)).Length;
        using var source = await OpenZipSourceAsync(StagedZip(token), result, token, ct);
        if (source is null) return null;
        var loaded = await ValidateAsync(source, result, includeOrders, ct);
        if (result.Errors.Count == 0) result.Token = token;
        return loaded;
    }

    /// <summary>Opens a backup ZIP after checking its structure, manifest and checksums. Adds errors to <paramref name="result"/> and returns null when it cannot be used.</summary>
    public async Task<ISnapshotSource?> OpenZipSourceAsync(string zipPath, RestoreInspection result, string token, CancellationToken ct)
    {
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { result.Errors.Add("The file is not a valid ZIP archive (it may be damaged or incomplete)."); return null; }
        using (zip)
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            if (names.Count != names.Distinct(StringComparer.OrdinalIgnoreCase).Count()) { result.Errors.Add("The ZIP contains duplicate entries."); return null; }
            var legacy = names.Contains(LegacyDbEntry);
            var bad = names.Where(n => n != ManifestEntry && (legacy ? n != LegacyDbEntry : !DataEntryName().IsMatch(n))).ToList();
            if (bad.Count > 0) { result.Errors.Add("The ZIP contains unexpected entries (" + string.Join(", ", bad.Take(5).Select(Shorten)) + "). Only manifest.json and the table files are allowed."); return null; }
            var manEntry = zip.GetEntry(ManifestEntry);
            if (manEntry is null || (legacy && zip.GetEntry(LegacyDbEntry) is null)) { result.Errors.Add("This is not a PantryGo backup: manifest.json is missing."); return null; }
            if (manEntry.Length > 1024 * 1024) { result.Errors.Add("manifest.json is too large."); return null; }
            if (zip.Entries.Sum(e => e.Length) > MaxDataBytes) { result.Errors.Add($"The backup expands to more than {MaxDataBytes / 1024 / 1024} MB."); return null; }

            BackupManifest? manifest;
            try
            {
                await using var ms = manEntry.Open();
                manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(ms, Json, ct);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException) { manifest = null; }
            if (manifest is null || manifest.Format != FormatName) { result.Errors.Add("manifest.json is not a PantryGo backup manifest."); return null; }
            result.Manifest = manifest;

            if (legacy)
            {
                if (manifest.FormatVersion != 1) { result.Errors.Add("The manifest does not match the backup's contents."); return null; }
                result.Kind = "PantryGo SQLite backup (earlier version); its data is converted to SQL Server";
                var dbFile = Path.Combine(paths.Staging, $"legacy-{token}.db");
                try
                {
                    await using (var src = zip.GetEntry(LegacyDbEntry)!.Open())
                    await using (var dst = File.Create(dbFile))
                        if (!await CopyLimitedAsync(src, dst, MaxDataBytes, ct)) { result.Errors.Add("The database in the backup is too large."); return null; }
                }
                catch (InvalidDataException) { result.Errors.Add("The database entry in the ZIP is damaged (decompression failed)."); return null; }
                if (!string.Equals(await Sha256FileAsync(dbFile, ct), manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
                {
                    result.Errors.Add("The database does not match the checksum in manifest.json: the backup is damaged or was modified.");
                    return null;
                }
                return OpenLegacySqlite(dbFile, result, Path.GetFileName(zipPath));
            }

            if (manifest.FormatVersion != 2) { result.Errors.Add($"Backup format version {manifest.FormatVersion} is not supported by this version of PantryGo."); return null; }
            result.Kind = "PantryGo backup (SQL Server)";
            var known = KnownMigrations;
            var newer = manifest.Migrations.Where(m => !known.Contains(m)).ToList();
            if (newer.Count > 0) { result.Errors.Add("The backup was made by a newer version of PantryGo (unknown database migrations: " + string.Join(", ", newer) + "). Upgrade this site first, then restore."); return null; }
            var docs = new Dictionary<string, JsonDocument>(StringComparer.Ordinal);
            try
            {
                foreach (var t in manifest.Tables)
                {
                    if (!DataEntryName().IsMatch(t.File) || t.File != $"data/{t.Name}.json") { result.Errors.Add($"manifest.json lists an invalid table file ({Shorten(t.File)})."); return null; }
                    if (Tables.All(x => x.Name != t.Name)) { result.Errors.Add($"The backup contains a table this version does not know ({t.Name}); it was made by a newer version."); return null; }
                    var e = zip.GetEntry(t.File);
                    if (e is null) { result.Errors.Add($"The backup is incomplete: {t.File} is missing."); return null; }
                    byte[] bytes;
                    try
                    {
                        await using var s = e.Open();
                        using var ms = new MemoryStream();
                        if (!await CopyLimitedAsync(s, ms, MaxDataBytes, ct)) { result.Errors.Add($"{t.File} is too large."); return null; }
                        bytes = ms.ToArray();
                    }
                    catch (InvalidDataException) { result.Errors.Add($"{t.File} is damaged (decompression failed)."); return null; }
                    if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), t.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Errors.Add($"{t.File} does not match its checksum in manifest.json: the backup is damaged or was modified.");
                        return null;
                    }
                    JsonDocument doc;
                    try { doc = JsonDocument.Parse(bytes, DocOptions); }
                    catch (JsonException) { result.Errors.Add($"{t.File} is not valid JSON."); return null; }
                    docs[t.Name] = doc;
                    if (!doc.RootElement.TryGetProperty("columns", out var cols) || cols.ValueKind != JsonValueKind.Array
                        || !doc.RootElement.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
                    { result.Errors.Add($"{t.File} does not have the expected structure."); return null; }
                    if (rows.GetArrayLength() != t.Rows) { result.Errors.Add($"{t.File} has {rows.GetArrayLength()} rows but the manifest says {t.Rows}."); return null; }
                }
                var unlisted = names.Where(n => n != ManifestEntry && manifest.Tables.All(t => t.File != n)).ToList();
                if (unlisted.Count > 0) { result.Errors.Add("The ZIP contains table files not listed in the manifest (" + string.Join(", ", unlisted.Take(3)) + ")."); return null; }
                var source = new JsonSnapshotSource(Path.GetFileName(zipPath), docs);
                docs = [];
                return source;
            }
            finally { foreach (var d in docs.Values) d.Dispose(); }
        }
    }

    /// <summary>Opens a SQLite database from the earlier PantryGo versions after integrity and version checks.</summary>
    public ISnapshotSource? OpenLegacySqlite(string dbFile, RestoreInspection result, string description)
    {
        var header = new byte[16];
        using (var f = File.OpenRead(dbFile)) { if (f.Read(header) != 16) header = []; }
        if (!header.AsSpan().SequenceEqual("SQLite format 3\0"u8)) { result.Errors.Add("The backup's database is not a SQLite database."); return null; }
        SqliteSnapshotSource? src = null;
        try
        {
            src = new SqliteSnapshotSource(dbFile, description);
            var check = src.IntegrityCheck();
            if (check != "ok") { result.Errors.Add($"The SQLite database is damaged (integrity_check: {Shorten(check)})."); src.Dispose(); return null; }
            var applied = src.AppliedMigrations();
            if (applied.Count == 0 || applied[0] != LegacySqliteMigrations[0]) { result.Errors.Add("This SQLite database is not a PantryGo database (migration history missing)."); src.Dispose(); return null; }
            var unknown = applied.Except(LegacySqliteMigrations).ToList();
            if (unknown.Count > 0) { result.Errors.Add("The SQLite database comes from an unknown PantryGo version (migrations: " + string.Join(", ", unknown) + ")."); src.Dispose(); return null; }
            result.Kind = result.Kind.Length > 0 ? result.Kind : "PantryGo SQLite database (earlier version); its data is converted to SQL Server";
            return src;
        }
        catch (SqliteException ex)
        {
            src?.Dispose();
            result.Errors.Add($"The SQLite database could not be read (SQLite error {ex.SqliteErrorCode}).");
            return null;
        }
    }

    /// <summary>Loads and validates all rows of <paramref name="source"/>, and checks what the restore needs on this database.</summary>
    public async Task<LoadedSnapshot?> ValidateAsync(ISnapshotSource source, RestoreInspection result, bool includeOrders, CancellationToken ct)
    {
        var loaded = LoadedSnapshot.Load(source, Tables, includeOrders);
        result.Errors.AddRange(loaded.Errors);
        result.Notes.AddRange(loaded.Notes.Where(n => !n.StartsWith(SnapshotSchema.KeyTable, StringComparison.Ordinal)));
        if (!includeOrders) result.Notes.Add("Order history is not included (use --include-orders to transfer it).");
        result.BackupCounts = loaded.Counts;
        if (!HasAdmin(loaded)) result.Notes.Add("Warning: the backup contains no administrator account. Afterwards, create one with 'create-admin' from your own computer.");
        await using var c = await OpenAsync(ct);
        result.CurrentCounts = await SqlServerSnapshot.CountsAsync(c, null, Tables, ct);
        var missing = await SqlServerSnapshot.MissingPermissionsAsync(c, Tables, ct);
        if (missing.Count > 0)
            result.Errors.Add("The database user lacks permissions a restore needs (" + string.Join(", ", missing.Take(6)) + (missing.Count > 6 ? ", …" : "")
                + "). Keeping the record IDs requires ALTER on the tables (db_owner or db_ddladmin). Use the hosting control panel's database restore instead, or ask the host for these permissions.");
        return result.Errors.Count == 0 ? loaded : null;
    }

    private bool HasAdmin(LoadedSnapshot s)
    {
        var roles = Tables.First(t => t.Name == "AspNetRoles");
        var (rid, rname) = (roles.IndexOf("Id"), roles.IndexOf("NormalizedName"));
        var adminRole = s.Rows["AspNetRoles"].FirstOrDefault(r => (string?)r[rname] == "ADMIN")?[rid];
        if (adminRole is null) return false;
        var ur = Tables.First(t => t.Name == "AspNetUserRoles");
        var ri = ur.IndexOf("RoleId");
        return s.Rows["AspNetUserRoles"].Any(r => Equals(r[ri], adminRole));
    }

    // ------------------------------------------------------------------ restore

    /// <summary>
    /// Restores a staged backup over the live database. <paramref name="ownerTraceId"/> is the restoring request's
    /// TraceIdentifier (let through the maintenance gate); null when run from the command line.
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(string token, string? ownerTraceId, string? user, CancellationToken ct = default)
    {
        var owner = ownerTraceId ?? "cli-" + token;
        if (!gate.TryBegin(owner)) return new(false, "Another restore is already running.", null);
        try
        {
            if (!await gate.WaitForIdleAsync(ownerTraceId is null ? 0 : 1, TimeSpan.FromSeconds(30), CancellationToken.None))
                return new(false, "The site stayed busy for 30 seconds, so the restore did not start. Try again.", null);
            if (!AppPaths.IsToken(token) || !File.Exists(StagedZip(token))) return new(false, "The uploaded backup has expired. Upload it again.", null);

            var inspection = new RestoreInspection { Source = File.Exists(StagedSource(token)) ? await File.ReadAllTextAsync(StagedSource(token), CancellationToken.None) : "uploaded backup" };
            using var source = await OpenZipSourceAsync(StagedZip(token), inspection, token, CancellationToken.None);
            var loaded = source is null ? null : await ValidateAsync(source, inspection, includeOrders: true, CancellationToken.None);
            if (loaded is null) return new(false, "The backup is no longer valid: " + string.Join(" ", inspection.Errors), null);

            var result = await ReplaceAllAsync(loaded, inspection.Source, user, takePreRestoreBackup: true);
            if (result.Success) DeleteStaged(token);
            return result;
        }
        finally { gate.End(owner); }
    }

    /// <summary>
    /// Replaces every application table with <paramref name="data"/> in one transaction. With
    /// <paramref name="takePreRestoreBackup"/>, the current data is first saved to backups/pre-restore-*.zip and the restore
    /// does not start if that fails.
    /// </summary>
    public async Task<RestoreResult> ReplaceAllAsync(LoadedSnapshot data, string sourceName, string? user, bool takePreRestoreBackup)
    {
        string? pre = null;
        if (takePreRestoreBackup)
        {
            try { pre = await SaveServerBackupAsync("pre-restore", user, CancellationToken.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqlException)
            {
                log.LogError(ex, "Pre-restore backup failed; restore cancelled.");
                return new(false, "The safety backup of the current data could not be saved (" + ex.GetType().Name + "), so nothing was changed. Check that the data folder is writable.", null);
            }
        }
        log.LogWarning("Restore started by {User} from {Source}; pre-restore backup {Pre}.", user, sourceName, pre);
        try
        {
            await using var c = await OpenAsync(CancellationToken.None);
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            await SqlServerSnapshot.ReplaceAsync(c, tx, Tables, data, hooks.StepAsync, CancellationToken.None);
            await hooks.StepAsync("before-commit");
            await tx.CommitAsync();
        }
        catch (Exception ex)
        {
            // The transaction was not committed: SQL Server rolls everything back, the data is exactly as before.
            log.LogError(ex, "Restore from {Source} failed and was rolled back.", sourceName);
            return new(false, $"The restore failed ({Shorten(ex.Message)}). It was rolled back: the database is exactly as it was before.", pre);
        }
        log.LogWarning("Restore completed by {User} from {Source}.", user, sourceName);
        return new(true, $"Restore complete from {sourceName}." + (pre is null ? "" : $" The previous data was saved as {Path.GetFileName(pre)}."), pre);
    }

    public void DeleteStaged(string? token)
    {
        if (!AppPaths.IsToken(token)) return;
        TryDelete(StagedZip(token!));
        TryDelete(StagedSource(token!));
        TryDelete(Path.Combine(paths.Staging, $"legacy-{token}.db"));
    }

    /// <summary>Row counts of every application table except roles (which the site creates at startup); used to refuse transfers into a database that already has data.</summary>
    public async Task<Dictionary<string, long>> CurrentCountsAsync(CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        return await SqlServerSnapshot.CountsAsync(c, null, Tables, ct);
    }

    /// <summary>What this deployment can do, checked live (never assumed): shown on the Backup page and by 'check-db'.</summary>
    public async Task<BackupCapabilities> CapabilitiesAsync(CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct);
        var missing = await SqlServerSnapshot.MissingPermissionsAsync(c, Tables, ct);
        async Task<bool> Has(string sql)
        {
            await using var cmd = new SqlCommand(sql, c);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 0) == 1;
        }
        return new BackupCapabilities(
            DataFolderWritable: paths.IsWritable(),
            MissingRestorePermissions: missing,
            CanBackupDatabase: await Has("SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'BACKUP DATABASE')"),
            CanAlterSchema: await Has("SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER')"),
            SnapshotIsolation: await Has("SELECT CAST(snapshot_isolation_state AS int) FROM sys.databases WHERE name = DB_NAME()"),
            IsDbOwner: await Has("SELECT IS_ROLEMEMBER('db_owner')"));
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<bool> CopyLimitedAsync(Stream src, Stream dst, long limit, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await src.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > limit) return false;
            await dst.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return true;
    }

    private static async Task<string> Sha256FileAsync(string file, CancellationToken ct)
    {
        await using var f = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
    }

    private static string Shorten(string s) => s.Length > 100 ? s[..100] + "…" : s;

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Write-through stream that computes the SHA-256 of everything written.</summary>
internal sealed class HashingStream(Stream inner) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    public string HashHex() => Convert.ToHexString(_hash.GetCurrentHash()).ToLowerInvariant();
    public override void Write(byte[] buffer, int offset, int count) { _hash.AppendData(buffer, offset, count); inner.Write(buffer, offset, count); }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { _hash.AppendData(buffer.Span); await inner.WriteAsync(buffer, ct); }
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
}

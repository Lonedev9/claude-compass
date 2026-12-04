using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Infrastructure;

namespace PantryGo.Web.Services;

public sealed class BackupManifest
{
    public string Format { get; set; } = BackupService.FormatName;
    public int FormatVersion { get; set; } = 1;
    public string? AppVersion { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }
    public string Database { get; set; } = BackupService.DbEntry;
    public long DatabaseBytes { get; set; }
    public string DatabaseSha256 { get; set; } = "";
    public List<string> Migrations { get; set; } = [];
    public Dictionary<string, long> Counts { get; set; } = [];
    public bool IncludesDataProtectionKeys { get; set; }
    public string Notes { get; set; } = "Contains the complete PantryGo database: users and password hashes, locations, menu (including menu images), branded QR images, orders and settings. Data Protection keys are not included.";
}

/// <summary>What a backup would replace, shown to the administrator before a restore.</summary>
public sealed class RestoreInspection
{
    public string? Token { get; set; }
    public string Source { get; set; } = "";
    public BackupManifest? Manifest { get; set; }
    public List<string> Errors { get; } = [];
    public List<string> Notes { get; } = [];
    public Dictionary<string, long> BackupCounts { get; set; } = [];
    public Dictionary<string, long> CurrentCounts { get; set; } = [];
    public List<string> PendingMigrations { get; set; } = [];
    public long DatabaseBytes { get; set; }
    public bool IsValid => Errors.Count == 0 && Token is not null;
}

public sealed record RestoreResult(bool Success, string Message, string? PreRestoreBackup);

/// <summary>Test seam: lets tests inject a failure in the middle of a restore to prove the rollback.</summary>
public class RestoreHooks
{
    public Func<string, Task>? OnStep { get; set; }
    internal Task StepAsync(string step) => OnStep?.Invoke(step) ?? Task.CompletedTask;
}

/// <summary>
/// Backup ZIPs (database copy made with SQLite's online backup API + manifest) and validated restores.
/// The restore runs in-process behind <see cref="MaintenanceGate"/>: new requests get 503, running requests are drained,
/// a pre-restore backup is taken, the live database is overwritten through the backup API (one transaction), migrations
/// are applied, and on any failure the pre-restore backup is copied back.
/// </summary>
public partial class BackupService(
    AppDbContext db, AppPaths paths, MaintenanceGate gate, RestoreHooks hooks, IServiceScopeFactory scopes,
    IOptions<PantryGoOptions> options, TimeProvider clock, ILogger<BackupService> log)
{
    public const string FormatName = "pantrygo-backup";
    public const string DbEntry = "pantrygo.db";
    public const string ManifestEntry = "manifest.json";

    /// <summary>Tables that every PantryGo database has; a backup without them is not a PantryGo backup.</summary>
    public static readonly string[] RequiredTables = ["__EFMigrationsHistory", "AspNetUsers", "AspNetRoles", "Buildings", "Floors", "Pantries", "Rooms", "Seats", "MenuItems", "Orders"];

    /// <summary>Counted for the "what will be replaced" summary.</summary>
    public static readonly (string Table, string Label)[] CountedTables =
    [
        ("AspNetUsers", "User accounts"), ("Buildings", "Buildings"), ("Floors", "Floors"), ("Pantries", "Pantries"), ("Rooms", "Rooms / locations"),
        ("Seats", "Seats"), ("MenuCategories", "Menu categories"), ("MenuItems", "Menu items"), ("MenuItemImages", "Menu images"),
        ("LocationQrImages", "Branded QR images"), ("Orders", "Orders"),
    ];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string LiveDatabasePath => new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;
    public long MaxUploadBytes => options.Value.MaxBackupUploadMegabytes * 1024L * 1024L;
    public long MaxDatabaseBytes => MaxUploadBytes * 8;
    private IReadOnlyList<string> KnownMigrations => db.Database.GetMigrations().ToList();
    private static string? AppVersion => typeof(BackupService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0];
    private string Ts() => clock.GetUtcNow().ToString("yyyyMMdd-HHmmss");

    // ------------------------------------------------------------------ backup

    /// <summary>Writes a backup ZIP of the live database to <paramref name="output"/>.</summary>
    public async Task<BackupManifest> WriteBackupZipAsync(Stream output, string? createdBy, CancellationToken ct = default)
    {
        paths.CleanStaging(TimeSpan.FromHours(2));
        var temp = Path.Combine(paths.Staging, $"backup-{AppPaths.NewToken()}.db");
        try
        {
            var check = await SqliteBackup.CopyToNewFileAsync(LiveDatabasePath, temp, singleFile: true, ct);
            if (check != "ok") throw new InvalidOperationException($"The backup copy failed its integrity check ({check}).");
            return await ZipDatabaseAsync(temp, output, createdBy, ct);
        }
        finally { TryDelete(temp); }
    }

    /// <summary>Wraps a database file (already a consistent copy) into a backup ZIP.</summary>
    public async Task<BackupManifest> ZipDatabaseAsync(string dbFile, Stream output, string? createdBy, CancellationToken ct = default)
    {
        var manifest = new BackupManifest
        {
            AppVersion = AppVersion, CreatedUtc = clock.GetUtcNow().UtcDateTime, CreatedBy = createdBy,
            DatabaseBytes = new FileInfo(dbFile).Length, DatabaseSha256 = await Sha256Async(dbFile, ct),
        };
        await using (var c = SqliteBackup.Open(dbFile, readOnly: true))
        {
            await c.OpenAsync(ct);
            manifest.Migrations = await AppliedMigrationsAsync(c, ct);
            manifest.Counts = await CountsAsync(c, ct);
        }
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        await using (var m = zip.CreateEntry(ManifestEntry, CompressionLevel.Optimal).Open())
            await JsonSerializer.SerializeAsync(m, manifest, Json, ct);
        await using (var e = zip.CreateEntry(DbEntry, CompressionLevel.Optimal).Open())
        await using (var f = File.OpenRead(dbFile))
            await f.CopyToAsync(e, ct);
        return manifest;
    }

    /// <summary>Server-side backups in the backups folder (from the CLI "backup" command or taken before a restore).</summary>
    public IReadOnlyList<FileInfo> ServerBackups() =>
        new DirectoryInfo(paths.Backups).EnumerateFiles("*.db").Where(f => ServerBackupName().IsMatch(f.Name))
            .OrderByDescending(f => f.LastWriteTimeUtc).Take(50).ToList();

    public FileInfo? FindServerBackup(string? name) =>
        name is not null && ServerBackupName().IsMatch(name) && File.Exists(Path.Combine(paths.Backups, name)) ? new FileInfo(Path.Combine(paths.Backups, name)) : null;

    [GeneratedRegex(@"^(pantrygo|pre-restore)-[0-9]{8}-[0-9]{6}\.db$")]
    private static partial Regex ServerBackupName();

    // ------------------------------------------------------------------ inspect

    private string StagedDb(string token) => Path.Combine(paths.Staging, $"restore-{token}.db");
    private string StagedManifest(string token) => Path.Combine(paths.Staging, $"restore-{token}.json");
    private string StagedSource(string token) => Path.Combine(paths.Staging, $"restore-{token}.src");

    /// <summary>Validates an uploaded backup ZIP and stages its database for a restore. Never touches the live database.</summary>
    public async Task<RestoreInspection> InspectZipAsync(Stream upload, string? fileName, CancellationToken ct = default)
    {
        paths.CleanStaging(TimeSpan.FromHours(2));
        var result = new RestoreInspection { Source = BrandedQrService.SafeFileName(fileName) ?? "upload" };
        var token = AppPaths.NewToken();
        var zipPath = Path.Combine(paths.Staging, $"upload-{token}.zip");
        try
        {
            // 1. Copy the upload with a hard size limit.
            await using (var f = File.Create(zipPath))
            {
                if (!await CopyLimitedAsync(upload, f, MaxUploadBytes, ct))
                {
                    result.Errors.Add($"The file is larger than the {options.Value.MaxBackupUploadMegabytes} MB limit.");
                    return result;
                }
            }
            // 2. ZIP structure: exactly manifest.json + pantrygo.db, no folders, no path tricks.
            ZipArchive zip;
            try { zip = ZipFile.OpenRead(zipPath); }
            catch (InvalidDataException) { result.Errors.Add("The file is not a valid ZIP archive (it may be damaged or incomplete)."); return result; }
            using (zip)
            {
                var names = zip.Entries.Select(e => e.FullName).ToList();
                var bad = names.Where(n => n is not (ManifestEntry or DbEntry)).ToList();
                if (bad.Count > 0) { result.Errors.Add("The ZIP contains unexpected entries (" + string.Join(", ", bad.Take(5).Select(Shorten)) + "). Only manifest.json and pantrygo.db are allowed."); return result; }
                if (names.Count != names.Distinct().Count()) { result.Errors.Add("The ZIP contains duplicate entries."); return result; }
                var dbEntry = zip.GetEntry(DbEntry);
                var manEntry = zip.GetEntry(ManifestEntry);
                if (dbEntry is null || manEntry is null) { result.Errors.Add("This is not a PantryGo backup: manifest.json or pantrygo.db is missing."); return result; }
                if (manEntry.Length > 1024 * 1024) { result.Errors.Add("manifest.json is too large."); return result; }
                if (dbEntry.Length > MaxDatabaseBytes) { result.Errors.Add($"The database in the backup is too large ({dbEntry.Length / 1024 / 1024} MB)."); return result; }

                BackupManifest? manifest;
                try
                {
                    await using var ms = manEntry.Open();
                    manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(ms, Json, ct);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException) { manifest = null; }
                if (manifest is null || manifest.Format != FormatName) { result.Errors.Add("manifest.json is not a PantryGo backup manifest."); return result; }
                if (manifest.FormatVersion != 1) { result.Errors.Add($"Backup format version {manifest.FormatVersion} is not supported by this version of PantryGo."); return result; }
                result.Manifest = manifest;

                // 3. Extract the database (streamed, size-limited) and compare its checksum with the manifest.
                var staged = StagedDb(token);
                try
                {
                    await using var src = dbEntry.Open();
                    await using var dst = File.Create(staged);
                    if (!await CopyLimitedAsync(src, dst, MaxDatabaseBytes, ct)) { result.Errors.Add("The database in the backup is too large."); return result; }
                }
                catch (InvalidDataException) { result.Errors.Add("The database entry in the ZIP is damaged (decompression failed)."); return result; }
                if (!string.Equals(await Sha256Async(staged, ct), manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
                {
                    result.Errors.Add("The database does not match the checksum in manifest.json: the backup is damaged or was modified.");
                    return result;
                }
                await File.WriteAllTextAsync(StagedManifest(token), JsonSerializer.Serialize(manifest, Json), ct);
            }
            // 4. SQLite-level checks.
            await InspectStagedAsync(token, result, ct);
            return result;
        }
        finally
        {
            TryDelete(zipPath);
            if (!result.IsValid) DeleteStaged(token);
        }
    }

    /// <summary>Stages one of the server's own backup files for a restore (used to undo a restore).</summary>
    public async Task<RestoreInspection> InspectServerBackupAsync(string name, CancellationToken ct = default)
    {
        var result = new RestoreInspection { Source = name };
        var file = FindServerBackup(name);
        if (file is null) { result.Errors.Add("That server backup does not exist."); return result; }
        var token = AppPaths.NewToken();
        try
        {
            await SqliteBackup.CopyToNewFileAsync(file.FullName, StagedDb(token), singleFile: true, ct);
            await InspectStagedAsync(token, result, ct);
        }
        catch (SqliteException ex) { result.Errors.Add($"The file is not a readable SQLite database ({ex.SqliteErrorCode})."); }
        finally { if (!result.IsValid) DeleteStaged(token); }
        return result;
    }

    /// <summary>Re-opens a staged restore (for the confirmation step); null if expired.</summary>
    public async Task<RestoreInspection?> GetStagedAsync(string? token, CancellationToken ct = default)
    {
        if (!AppPaths.IsToken(token) || !File.Exists(StagedDb(token!))) return null;
        var result = new RestoreInspection { Source = File.Exists(StagedSource(token!)) ? await File.ReadAllTextAsync(StagedSource(token!), ct) : "uploaded backup" };
        if (File.Exists(StagedManifest(token!)))
            result.Manifest = JsonSerializer.Deserialize<BackupManifest>(await File.ReadAllTextAsync(StagedManifest(token!), ct), Json);
        await InspectStagedAsync(token!, result, ct);
        return result;
    }

    private async Task InspectStagedAsync(string token, RestoreInspection result, CancellationToken ct)
    {
        var staged = StagedDb(token);
        result.DatabaseBytes = new FileInfo(staged).Length;
        var header = new byte[16];
        await using (var f = File.OpenRead(staged)) { if (await f.ReadAsync(header, ct) != 16) header = []; }
        if (!header.AsSpan().SequenceEqual("SQLite format 3\0"u8)) { result.Errors.Add("The backup's database is not a SQLite database."); return; }
        try
        {
            var check = await SqliteBackup.IntegrityCheckAsync(staged, ct);
            if (check != "ok") { result.Errors.Add($"The backup's database is damaged (integrity_check: {Shorten(check)})."); return; }
            await using var c = SqliteBackup.Open(staged, readOnly: true);
            await c.OpenAsync(ct);
            var tables = await TablesAsync(c, ct);
            var missing = RequiredTables.Where(t => !tables.Contains(t)).ToList();
            if (missing.Count > 0) { result.Errors.Add("This database is not a PantryGo database (missing tables: " + string.Join(", ", missing) + ")."); return; }
            var applied = await AppliedMigrationsAsync(c, ct);
            var known = KnownMigrations;
            var unknown = applied.Where(m => !known.Contains(m)).ToList();
            if (unknown.Count > 0) { result.Errors.Add("The backup was made by a newer version of PantryGo (unknown database migrations: " + string.Join(", ", unknown) + "). Upgrade this site first, then restore."); return; }
            if (applied.Count == 0 || applied[0] != known[0]) { result.Errors.Add("The backup's migration history is incomplete; it cannot be restored safely."); return; }
            result.PendingMigrations = known.Where(m => !applied.Contains(m)).ToList();
            if (result.PendingMigrations.Count > 0)
                result.Notes.Add($"The backup is from an older version; {result.PendingMigrations.Count} database update(s) will be applied automatically after the restore.");
            var fk = await ScalarAsync(c, "SELECT count(*) FROM pragma_foreign_key_check;", ct);
            if (fk > 0) { result.Errors.Add($"The backup's database has {fk} broken relationship(s) (foreign_key_check)."); return; }
            var (bp, lp) = (await ScalarAsync(c, "PRAGMA page_size;", ct), await LivePageSizeAsync(ct));
            if (bp != lp) { result.Errors.Add($"The backup uses a different SQLite page size ({bp} vs {lp}); restore it offline with the procedure in OPERATIONS.md."); return; }
            if (await ScalarAsync(c, "SELECT count(*) FROM AspNetUsers u JOIN AspNetUserRoles ur ON ur.UserId = u.Id JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE r.Name = 'Admin';", ct) == 0)
                result.Notes.Add("Warning: the backup contains no administrator account. After the restore you will need to run 'create-admin' on the server.");
            result.BackupCounts = await CountsAsync(c, ct);
            await using (var live = SqliteBackup.Open(LiveDatabasePath, readOnly: true))
            {
                await live.OpenAsync(ct);
                result.CurrentCounts = await CountsAsync(live, ct);
            }
            result.Token = token;
            await File.WriteAllTextAsync(StagedSource(token), result.Source, ct);
        }
        catch (SqliteException ex) { result.Errors.Add($"The backup's database could not be read (SQLite error {ex.SqliteErrorCode}: {Shorten(ex.Message)})."); }
    }

    // ------------------------------------------------------------------ restore

    /// <summary>
    /// Restores a staged backup over the live database. <paramref name="ownerTraceId"/> is the restoring request's
    /// TraceIdentifier (it is let through the maintenance gate); null when run from the command line with the site stopped.
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(string token, string? ownerTraceId, string? user, CancellationToken ct = default)
    {
        var owner = ownerTraceId ?? "cli-" + token;
        if (!gate.TryBegin(owner)) return new(false, "Another restore is already running.", null);
        try
        {
            if (!await gate.WaitForIdleAsync(ownerTraceId is null ? 0 : 1, TimeSpan.FromSeconds(30), CancellationToken.None))
                return new(false, "The site stayed busy for 30 seconds, so the restore did not start. Try again, or use the offline procedure.", null);

            var inspection = await GetStagedAsync(token, CancellationToken.None);
            if (inspection is null) return new(false, "The uploaded backup has expired. Upload it again.", null);
            if (!inspection.IsValid) return new(false, "The backup is no longer valid: " + string.Join(" ", inspection.Errors), null);

            var live = LiveDatabasePath;
            var pre = Path.Combine(paths.Backups, $"pre-restore-{Ts()}.db");
            var preCheck = await SqliteBackup.CopyToNewFileAsync(live, pre, singleFile: true, CancellationToken.None);
            if (preCheck != "ok") return new(false, $"The safety backup of the current database failed its integrity check ({preCheck}); nothing was changed.", null);
            log.LogWarning("Restore started by {User} from {Source}; pre-restore backup {Pre}.", user, inspection.Source, pre);

            SqliteConnection.ClearAllPools();
            try
            {
                await SqliteBackup.CopyIntoAsync(StagedDb(token), live, CancellationToken.None);
                await hooks.StepAsync("after-copy");
                await AfterRestoreAsync(live);
                await hooks.StepAsync("after-migrate");
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Restore failed; rolling back to {Pre}.", pre);
                try
                {
                    SqliteConnection.ClearAllPools();
                    await SqliteBackup.CopyIntoAsync(pre, live, CancellationToken.None);
                    await AfterRestoreAsync(live);
                }
                catch (Exception rollbackEx)
                {
                    log.LogCritical(rollbackEx, "Rollback after failed restore also failed. Pre-restore backup: {Pre}", pre);
                    gate.SetFatal(pre);
                    return new(false, $"The restore failed and the automatic rollback also failed. The site is now in maintenance mode. Follow the offline procedure in OPERATIONS.md using the pre-restore backup {Path.GetFileName(pre)}.", pre);
                }
                return new(false, $"The restore failed ({Shorten(ex.Message)}). The database was put back exactly as it was before; nothing was lost. Pre-restore backup: {Path.GetFileName(pre)}.", pre);
            }
            DeleteStaged(token);
            log.LogWarning("Restore completed by {User} from {Source}.", user, inspection.Source);
            return new(true, $"Restore complete from {inspection.Source}. The previous database was saved as {Path.GetFileName(pre)}.", pre);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            gate.End(owner);
        }
    }

    private async Task AfterRestoreAsync(string live)
    {
        var check = await SqliteBackup.IntegrityCheckAsync(live);
        if (check != "ok") throw new InvalidOperationException($"integrity_check after copy: {check}");
        await using var scope = scopes.CreateAsyncScope();
        var fresh = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await fresh.Database.MigrateAsync();
        await fresh.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        await RoleSeeder.EnsureRolesAsync(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>());
    }

    public void DeleteStaged(string? token)
    {
        if (!AppPaths.IsToken(token)) return;
        TryDelete(StagedDb(token!));
        TryDelete(StagedManifest(token!));
        TryDelete(StagedSource(token!));
    }

    // ------------------------------------------------------------------ helpers

    private async Task<long> LivePageSizeAsync(CancellationToken ct)
    {
        await using var c = SqliteBackup.Open(LiveDatabasePath, readOnly: true);
        await c.OpenAsync(ct);
        return await ScalarAsync(c, "PRAGMA page_size;", ct);
    }

    private static async Task<HashSet<string>> TablesAsync(SqliteConnection c, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) set.Add(r.GetString(0));
        return set;
    }

    private static async Task<List<string>> AppliedMigrationsAsync(SqliteConnection c, CancellationToken ct)
    {
        var list = new List<string>();
        if (!(await TablesAsync(c, ct)).Contains("__EFMigrationsHistory")) return list;
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId;";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    private static async Task<Dictionary<string, long>> CountsAsync(SqliteConnection c, CancellationToken ct)
    {
        var tables = await TablesAsync(c, ct);
        var d = new Dictionary<string, long>();
        foreach (var (t, _) in CountedTables)
            if (tables.Contains(t)) d[t] = await ScalarAsync(c, $"SELECT count(*) FROM \"{t}\";", ct);
        return d;
    }

    private static async Task<long> ScalarAsync(SqliteConnection c, string sql, CancellationToken ct)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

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

    private static async Task<string> Sha256Async(string file, CancellationToken ct)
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

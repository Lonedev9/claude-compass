using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Infrastructure;

/// <summary>
/// Server-side maintenance commands. They run instead of the web host when the first argument
/// is a known command, e.g. <c>PantryGo.Web.exe create-admin --username admin --email a@b.c</c>.
/// There is deliberately no web page that can create the first administrator.
/// </summary>
public static class CliCommands
{
    public static readonly string[] Names = ["create-admin", "create-admin-script", "migrate", "check-db", "seed-demo", "backup", "restore", "transfer-sqlite", "import-dataverse", "help"];

    public static bool IsCommand(string[] args) => args.Length > 0 && Names.Contains(args[0], StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(WebApplication app, string[] args, TextReader input, TextWriter output)
    {
        var command = args[0].ToLowerInvariant();
        var options = ParseOptions(args.Skip(1).ToArray());
        await using var scope = app.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        if (command is not ("help" or "create-admin-script"))
        {
            var cs = app.Configuration.GetConnectionString(DbSettings.ConnectionStringName);
            if (DbSettings.Problem(cs) is { } problem) { output.WriteLine(problem); return 1; }
            output.WriteLine($"Database: {DbSettings.Describe(cs)}");
            try { await DatabaseStartup.ProbeAsync(cs!, allowMissingDatabase: true, CancellationToken.None); }
            catch (Microsoft.Data.SqlClient.SqlException ex)
            {
                output.WriteLine("Cannot connect: " + DatabaseStartup.Explain(ex));
                return 1;
            }
        }

        switch (command)
        {
            case "migrate":
                await db.Database.MigrateAsync();
                await RoleSeeder.EnsureRolesAsync(sp.GetRequiredService<RoleManager<IdentityRole>>());
                output.WriteLine("Database is up to date (schema and roles).");
                return 0;
            case "create-admin":
                await db.Database.MigrateAsync();
                return await CreateAdminAsync(sp, options, input, output);
            case "create-admin-script":
                return await CreateAdminScriptAsync(sp, options, input, output);
            case "check-db":
                return await CheckDbAsync(sp, db, output);
            case "backup":
                return await BackupAsync(sp, options, output);
            case "restore":
                return await RestoreAsync(sp, options, output);
            case "transfer-sqlite":
                await db.Database.MigrateAsync();
                return await TransferSqliteAsync(sp, options, output);
            case "import-dataverse":
                await db.Database.MigrateAsync();
                return await ImportDataverseAsync(sp, db, options, output);
            case "seed-demo":
                await db.Database.MigrateAsync();
                if (!options.ContainsKey("yes"))
                {
                    output.WriteLine("seed-demo inserts SAMPLE buildings, rooms and menu items for local testing.");
                    output.WriteLine("Re-run with --yes to confirm. Do not use on a production database.");
                    return 1;
                }
                var added = await DemoData.SeedAsync(db);
                output.WriteLine(added ? "Demo data added." : "Database already has master data; nothing added.");
                return 0;
            default:
                output.WriteLine("""
                    Commands:
                      Run them on your own computer with ConnectionStrings__PantryGo (or appsettings.Secrets.json)
                      pointing at the target SQL Server database; no command is needed on the web server.

                      create-admin --username <name> [--email <email>] [--display-name <name>] [--password-stdin]
                          Creates an Administrator account. The password is prompted for (not echoed),
                          or read from the first line of standard input with --password-stdin.
                          Refuses if an administrator already exists unless --additional is given.
                      create-admin-script --username <name> [--email <email>] [--additional] --out <file.sql>
                          For when the database cannot be reached from your computer: writes a T-SQL script
                          (password hash only, never the password) to run once in the host's SQL tool.
                      migrate        Applies database migrations and exits.
                      check-db       Shows the SQL Server version, collation, pending migrations and which
                          features this database user's permissions allow (restore, schema changes).
                      backup [--out <file.zip>]
                          Writes a logical backup ZIP (all tables, consistent, with checksums).
                          Default: <data directory>/backups/pantrygo-<UTC timestamp>.zip
                      restore --file <backup.zip | name of a file in the backups folder> [--yes]
                          Validates the backup and shows what will be replaced; with --yes saves
                          backups/pre-restore-<timestamp>.zip and replaces all data in one transaction.
                      transfer-sqlite --source <pantrygo.db | SQLite backup .zip> [--include-orders] [--yes]
                          Copies data from the earlier SQLite version (accounts and password hashes, locations,
                          menu and images, branded QR images; orders with --include-orders) into an EMPTY
                          SQL Server database, keeping all IDs. Without --yes it only validates.
                      seed-demo --yes  Adds sample data for local testing (only if the database is empty).
                      import-dataverse --source <data.zip | data.xml | folder> [--images <folder>] [--dry-run]
                          Imports buildings, floors, pantries, rooms, seats and the menu (categories, items,
                          images, modifier groups, modifiers, links) from a Dataverse export, keeping the
                          Dataverse auto-number IDs. Takes a backup first; all-or-nothing; never touches
                          user accounts or orders. --dry-run validates and reports without writing.
                    """);
                return command == "help" ? 0 : 1;
        }
    }

    private static async Task<int> CreateAdminAsync(IServiceProvider sp, Dictionary<string, string?> options, TextReader input, TextWriter output)
    {
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        await RoleSeeder.EnsureRolesAsync(roles);

        var userName = options.GetValueOrDefault("username");
        var email = options.GetValueOrDefault("email");
        if (string.IsNullOrWhiteSpace(userName))
        {
            output.WriteLine("--username is required (--email is optional).");
            return 1;
        }

        var existingAdmins = await users.GetUsersInRoleAsync(Roles.Admin);
        if (existingAdmins.Count > 0 && !options.ContainsKey("additional"))
        {
            output.WriteLine($"An administrator already exists ({existingAdmins.Count}). Sign in as an administrator to add users,");
            output.WriteLine("or pass --additional to create another administrator from the server console.");
            return 1;
        }
        if (await users.FindByNameAsync(userName) is not null)
        {
            output.WriteLine($"User '{userName}' already exists.");
            return 1;
        }

        string? password;
        if (options.ContainsKey("password-stdin"))
        {
            password = input.ReadLine();
        }
        else
        {
            password = ReadSecret(output, "Password: ");
            var confirm = ReadSecret(output, "Confirm password: ");
            if (password != confirm)
            {
                output.WriteLine("Passwords do not match.");
                return 1;
            }
        }
        if (string.IsNullOrEmpty(password))
        {
            output.WriteLine("A password is required.");
            return 1;
        }

        var user = new ApplicationUser
        {
            UserName = userName.Trim(),
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            EmailConfirmed = !string.IsNullOrWhiteSpace(email),
            DisplayName = options.GetValueOrDefault("display-name") ?? userName.Trim(),
            CreatedAtUtc = DateTime.UtcNow,
            LockoutEnabled = true,
        };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) output.WriteLine("  - " + e.Description);
            return 1;
        }
        await users.AddToRoleAsync(user, Roles.Admin);
        output.WriteLine($"Administrator '{user.UserName}' created. Sign in at /Account/Login.");
        return 0;
    }

    private static async Task<int> CheckDbAsync(IServiceProvider sp, AppDbContext db, TextWriter output)
    {
        try { await DatabaseStartup.ProbeAsync(db.Database.GetConnectionString()!, allowMissingDatabase: false, CancellationToken.None); }
        catch (Microsoft.Data.SqlClient.SqlException ex)
        {
            output.WriteLine("Cannot open the database: " + DatabaseStartup.Explain(ex));
            return 1;
        }
        var facts = await db.Database.SqlQueryRaw<DatabaseStartup.ServerFacts>(
            "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS Version, CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128)) AS Collation, " +
            "CAST(compatibility_level AS int) AS CompatibilityLevel FROM sys.databases WHERE name = DB_NAME()").SingleAsync();
        output.WriteLine($"SQL Server {facts.Version}; database collation {facts.Collation}; compatibility level {facts.CompatibilityLevel}" +
            (facts.CompatibilityLevel < DbSettings.DefaultCompatibilityLevel ? " (below 130: set PantryGo:SqlCompatibilityLevel to it)" : ""));
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        output.WriteLine(pending.Count == 0 ? "Schema: up to date." : $"Schema: {pending.Count} migration(s) pending ({string.Join(", ", pending)}); run 'migrate' or start the site.");
        var svc = sp.GetRequiredService<PantryGo.Web.Services.BackupService>();
        if (pending.Count == 0)
        {
            var caps = await svc.CapabilitiesAsync();
            output.WriteLine($"db_owner: {Yn(caps.IsDbOwner)}; can change schema (migrations): {Yn(caps.CanAlterSchema)}");
            output.WriteLine("In-app restore and transfer-sqlite (keep IDs): " + (caps.MissingRestorePermissions.Count == 0 ? "allowed" : "NOT allowed, missing " + string.Join(", ", caps.MissingRestorePermissions.Take(5))));
            output.WriteLine($"BACKUP DATABASE permission: {Yn(caps.CanBackupDatabase)} (.bak files are written on the SQL Server machine; use the host's control panel to create and download them)");
            output.WriteLine($"Snapshot isolation (non-blocking backups): {Yn(caps.SnapshotIsolation)}");
            var counts = await svc.CurrentCountsAsync();
            output.WriteLine("Rows: " + string.Join(", ", PantryGo.Web.Services.BackupService.CountedTables.Select(t => $"{t.Label} {counts.GetValueOrDefault(t.Table)}")));
        }
        return 0;
        static string Yn(bool b) => b ? "yes" : "no";
    }

    private static async Task<int> BackupAsync(IServiceProvider sp, Dictionary<string, string?> options, TextWriter output)
    {
        var svc = sp.GetRequiredService<PantryGo.Web.Services.BackupService>();
        var target = options.GetValueOrDefault("out");
        if (string.IsNullOrWhiteSpace(target))
        {
            output.WriteLine($"Backup written to {await svc.SaveServerBackupAsync("pantrygo", "command line")}.");
            return 0;
        }
        target = Path.GetFullPath(target);
        if (!target.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { output.WriteLine("--out must name a .zip file."); return 1; }
        if (File.Exists(target)) { output.WriteLine($"Refusing to overwrite existing file {target}."); return 1; }
        PantryGo.Web.Services.BackupManifest m;
        await using (var f = new FileStream(target, FileMode.CreateNew))
            m = await svc.WriteBackupZipAsync(f, "command line");
        output.WriteLine($"Backup ZIP written to {target} ({m.Tables.Count} tables, {m.Counts.Values.Sum()} rows).");
        return 0;
    }

    private static void PrintInspection(PantryGo.Web.Services.RestoreInspection inspection, TextWriter output, string afterLabel)
    {
        if (inspection.Kind.Length > 0) output.WriteLine("Source: " + inspection.Kind + ".");
        if (inspection.Manifest is { CreatedUtc.Year: > 2000 } m) output.WriteLine($"Backup created {m.CreatedUtc:yyyy-MM-dd HH:mm} UTC by {m.CreatedBy ?? "?"} (PantryGo {m.AppVersion ?? "?"}).");
        output.WriteLine($"                       now  ->  {afterLabel}");
        foreach (var (t, label) in PantryGo.Web.Services.BackupService.CountedTables)
            output.WriteLine($"  {label,-20} {inspection.CurrentCounts.GetValueOrDefault(t),5}  ->  {inspection.BackupCounts.GetValueOrDefault(t)}");
        foreach (var n in inspection.Notes) output.WriteLine("  note: " + n);
    }

    private static async Task<int> RestoreAsync(IServiceProvider sp, Dictionary<string, string?> options, TextWriter output)
    {
        var file = options.GetValueOrDefault("file");
        if (string.IsNullOrWhiteSpace(file)) { output.WriteLine("Missing --file <backup.zip | backups folder file name>. See 'help'."); return 1; }
        var svc = sp.GetRequiredService<PantryGo.Web.Services.BackupService>();
        PantryGo.Web.Services.RestoreInspection inspection;
        if (svc.FindServerBackup(file) is not null) inspection = await svc.InspectServerBackupAsync(file);
        else if (File.Exists(file))
        {
            await using var s = File.OpenRead(file);
            inspection = await svc.InspectZipAsync(s, Path.GetFileName(file));
        }
        else { output.WriteLine($"File not found: {file}"); return 1; }

        if (!inspection.IsValid)
        {
            output.WriteLine("The backup cannot be restored. Nothing was changed.");
            foreach (var e in inspection.Errors) output.WriteLine("  ERROR: " + e);
            return 1;
        }
        PrintInspection(inspection, output, "after restore");
        if (!options.ContainsKey("yes"))
        {
            svc.DeleteStaged(inspection.Token);
            output.WriteLine("Validation passed. Re-run with --yes to replace ALL current data (a pre-restore backup is saved first).");
            return 1;
        }
        var result = await svc.RestoreAsync(inspection.Token!, null, "command line");
        output.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }

    /// <summary>
    /// Moves the data of the earlier SQLite version into an empty SQL Server database, keeping every ID (QR codes contain
    /// room IDs) and the password hashes (users keep their passwords). Validates everything before writing; one transaction.
    /// </summary>
    private static async Task<int> TransferSqliteAsync(IServiceProvider sp, Dictionary<string, string?> options, TextWriter output)
    {
        var source = options.GetValueOrDefault("source");
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) { output.WriteLine("Missing or not found: --source <pantrygo.db | SQLite backup .zip>. See 'help'."); return 1; }
        var svc = sp.GetRequiredService<PantryGo.Web.Services.BackupService>();
        var includeOrders = options.ContainsKey("include-orders");

        // Never overwrite data: the target may only contain the roles the site creates on first start.
        var current = await svc.CurrentCountsAsync();
        var nonEmpty = current.Where(kv => kv.Key != "AspNetRoles" && kv.Value > 0).ToList();
        if (nonEmpty.Count > 0)
        {
            output.WriteLine("The target database already contains data (" + string.Join(", ", nonEmpty.Select(kv => $"{kv.Key} {kv.Value}")) + ").");
            output.WriteLine("transfer-sqlite only writes into an empty database. To replace existing data use 'restore' (which saves a pre-restore backup).");
            return 1;
        }

        var inspection = new PantryGo.Web.Services.RestoreInspection { Source = Path.GetFileName(source) };
        var token = AppPaths.NewToken();
        PantryGo.Web.Services.ISnapshotSource? src;
        string? copy = null;
        if (source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            src = await svc.OpenZipSourceAsync(Path.GetFullPath(source), inspection, token, default);
        else
        {
            // Read a private copy so a running SQLite site (or its -wal file) is never touched.
            copy = Path.Combine(sp.GetRequiredService<AppPaths>().Staging, $"transfer-{token}.db");
            await using (var s = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.GetFullPath(source)};Mode=ReadOnly;Pooling=False"))
            await using (var d = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={copy};Pooling=False"))
            {
                await s.OpenAsync(); await d.OpenAsync();
                s.BackupDatabase(d);
            }
            src = svc.OpenLegacySqlite(copy, inspection, Path.GetFileName(source));
        }
        try
        {
            var loaded = src is null ? null : await svc.ValidateAsync(src, inspection, includeOrders, default);
            if (loaded is null)
            {
                output.WriteLine("The source cannot be transferred. Nothing was changed.");
                foreach (var e in inspection.Errors) output.WriteLine("  ERROR: " + e);
                return 1;
            }
            PrintInspection(inspection, output, "after transfer");
            if (!options.ContainsKey("yes"))
            {
                output.WriteLine("Validation passed. Re-run with --yes to write this data into the SQL Server database.");
                return 1;
            }
            var result = await svc.ReplaceAllAsync(loaded, inspection.Source, "transfer-sqlite", takePreRestoreBackup: false);
            output.WriteLine(result.Success ? "Transfer complete. Every ID and password hash was kept; users sign in with their existing passwords." : result.Message);
            if (!result.Success) return 1;
            var after = await svc.CurrentCountsAsync();
            var mismatch = loaded.Counts.Where(kv => after.GetValueOrDefault(kv.Key) != kv.Value).ToList();
            if (mismatch.Count > 0) { output.WriteLine("WARNING: row counts differ after the transfer: " + string.Join(", ", mismatch.Select(m => m.Key))); return 1; }
            output.WriteLine("Verified: row counts in SQL Server match the source for every table.");
            return 0;
        }
        finally
        {
            src?.Dispose();
            svc.DeleteStaged(token);
            if (copy is not null) try { File.Delete(copy); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Writes a one-time T-SQL script that creates an administrator, for hosts whose database cannot be reached from the
    /// administrator's computer. The script holds the password HASH (PBKDF2, as Identity stores it), never the password.
    /// </summary>
    private static async Task<int> CreateAdminScriptAsync(IServiceProvider sp, Dictionary<string, string?> options, TextReader input, TextWriter output)
    {
        var userName = options.GetValueOrDefault("username")?.Trim();
        var outFile = options.GetValueOrDefault("out");
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(outFile)) { output.WriteLine("--username and --out <file.sql> are required."); return 1; }
        if (File.Exists(outFile)) { output.WriteLine($"Refusing to overwrite existing file {outFile}."); return 1; }
        var email = options.GetValueOrDefault("email")?.Trim();
        string? password;
        if (options.ContainsKey("password-stdin")) password = input.ReadLine();
        else
        {
            password = ReadSecret(output, "Password: ");
            if (password != ReadSecret(output, "Confirm password: ")) { output.WriteLine("Passwords do not match."); return 1; }
        }
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid().ToString(), UserName = userName, Email = string.IsNullOrWhiteSpace(email) ? null : email,
            EmailConfirmed = !string.IsNullOrWhiteSpace(email), DisplayName = options.GetValueOrDefault("display-name") ?? userName,
            CreatedAtUtc = DateTime.UtcNow, LockoutEnabled = true, SecurityStamp = Guid.NewGuid().ToString("N").ToUpperInvariant(),
            ConcurrencyStamp = Guid.NewGuid().ToString(),
        };
        foreach (var v in users.PasswordValidators)
        {
            var r = await v.ValidateAsync(users, user, password ?? "");
            if (!r.Succeeded) { foreach (var e in r.Errors) output.WriteLine("  - " + e.Description); return 1; }
        }
        user.PasswordHash = users.PasswordHasher.HashPassword(user, password!);
        var norm = sp.GetRequiredService<ILookupNormalizer>();
        static string Q(string? v) => v is null ? "NULL" : "N'" + v.Replace("'", "''") + "'";
        var guardAdmin = options.ContainsKey("additional") ? "" : """
            IF EXISTS (SELECT 1 FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId WHERE r.NormalizedName = N'ADMIN')
                THROW 50002, 'An administrator already exists. Sign in as that administrator to add users.', 1;
            """;
        var sql = $"""
            -- PantryGo: create the administrator '{userName.Replace("\r", "").Replace("\n", "")}'. Run ONCE in the SQL tool of your hosting control panel,
            -- AFTER the site has started once (it creates the tables and roles). Delete this file afterwards: it contains a password hash.
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            IF NOT EXISTS (SELECT 1 FROM dbo.AspNetRoles WHERE NormalizedName = N'ADMIN')
                THROW 50001, 'The Admin role does not exist yet: start the site once, then run this script again.', 1;
            {guardAdmin}
            IF EXISTS (SELECT 1 FROM dbo.AspNetUsers WHERE NormalizedUserName = {Q(norm.NormalizeName(userName))})
                THROW 50003, 'A user with this name already exists.', 1;
            INSERT INTO dbo.AspNetUsers (Id, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed, PasswordHash, SecurityStamp,
                ConcurrencyStamp, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount, DisplayName, MustChangePassword, CreatedAtUtc)
            VALUES ({Q(user.Id)}, {Q(user.UserName)}, {Q(norm.NormalizeName(userName))}, {Q(user.Email)}, {Q(user.Email is null ? null : norm.NormalizeEmail(user.Email))},
                {(user.EmailConfirmed ? 1 : 0)}, {Q(user.PasswordHash)}, {Q(user.SecurityStamp)}, {Q(user.ConcurrencyStamp)}, 0, 0, 1, 0, {Q(user.DisplayName)}, 0,
                '{user.CreatedAtUtc:yyyy-MM-ddTHH:mm:ss}');
            INSERT INTO dbo.AspNetUserRoles (UserId, RoleId) SELECT {Q(user.Id)}, Id FROM dbo.AspNetRoles WHERE NormalizedName = N'ADMIN';
            COMMIT TRANSACTION;
            PRINT 'Administrator created.';

            """;
        await File.WriteAllTextAsync(outFile, sql);
        output.WriteLine($"Script written to {Path.GetFullPath(outFile)}. Run it once in the host's SQL tool after the site has started, then delete it.");
        return 0;
    }

    private static async Task<int> ImportDataverseAsync(IServiceProvider sp, AppDbContext db, Dictionary<string, string?> options, TextWriter output)
    {
        var source = options.GetValueOrDefault("source");
        if (string.IsNullOrWhiteSpace(source))
        {
            output.WriteLine("Missing --source <data.zip | data.xml | folder of .csv/.xlsx files>. See 'help'.");
            return 1;
        }
        var images = options.GetValueOrDefault("images");
        if (images is not null && !Directory.Exists(images)) { output.WriteLine($"Images folder not found: {images}"); return 1; }
        var dryRun = options.ContainsKey("dry-run");

        DvDataset ds;
        try { ds = DataverseReader.Load(source); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            output.WriteLine($"Could not read the export: {ex.Message}");
            return 1;
        }
        foreach (var n in ds.SourceNotes) output.WriteLine("  source: " + n);
        if (ds.Entities.Keys.All(k => k is "cr844_ordermaster" or "cr844_orderitemdetail" or "cr844_orderitemmodifier" || !DataverseReader.Tables.Any(t => t.Entity == k)))
        {
            output.WriteLine("The export contains no PantryGo master-data or menu rows. Nothing to import.");
            return 1;
        }

        if (!dryRun)
        {
            output.WriteLine("Taking a backup before importing…");
            try { output.WriteLine("Backup written to " + await sp.GetRequiredService<PantryGo.Web.Services.BackupService>().SaveServerBackupAsync("pantrygo", "import-dataverse")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.SqlClient.SqlException)
            {
                output.WriteLine($"Backup failed ({ex.GetType().Name}); import cancelled.");
                return 1;
            }
        }

        var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PantryGo.Web.Services.PantryGoOptions>>().Value;
        var report = await new DataverseImporter(db, opts.MaxImageBytes, DateTime.UtcNow).RunAsync(ds, images, commit: !dryRun);
        foreach (var l in report.Lines) output.WriteLine("  " + l);
        foreach (var w in report.Warnings) output.WriteLine("  warning: " + w);
        foreach (var e in report.Errors) output.WriteLine("  ERROR: " + e);
        if (report.Errors.Count > 0)
        {
            output.WriteLine($"{report.Errors.Count} error(s): nothing was written. Fix the export and run again.");
            return 1;
        }
        output.WriteLine(dryRun ? "Dry run: the import would succeed. Nothing was written." : "Import complete.");
        return 0;
    }

    private static string? ReadSecret(TextWriter output, string prompt)
    {
        output.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine();
        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
            if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
        }
        output.WriteLine();
        return sb.ToString();
    }

    private static Dictionary<string, string?> ParseOptions(string[] args)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var key = args[i][2..];
            string? value = null;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) value = args[++i];
            result[key] = value;
        }
        return result;
    }
}

public static class RoleSeeder
{
    public static async Task EnsureRolesAsync(RoleManager<IdentityRole> roles)
    {
        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole(role));
        }
    }
}

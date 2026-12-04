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
    public static readonly string[] Names = ["create-admin", "migrate", "seed-demo", "backup", "restore", "import-dataverse", "help"];

    public static bool IsCommand(string[] args) => args.Length > 0 && Names.Contains(args[0], StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(WebApplication app, string[] args, TextReader input, TextWriter output)
    {
        var command = args[0].ToLowerInvariant();
        var options = ParseOptions(args.Skip(1).ToArray());
        await using var scope = app.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        if (command != "help")
            output.WriteLine($"Database: {new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource}");

        switch (command)
        {
            case "migrate":
                await db.Database.MigrateAsync();
                output.WriteLine("Database is up to date.");
                return 0;
            case "create-admin":
                await db.Database.MigrateAsync();
                return await CreateAdminAsync(sp, options, input, output);
            case "backup":
                if (options.GetValueOrDefault("out") is { } o && o.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    return await BackupZipAsync(sp, o, output);
                return await BackupAsync(db, options, output);
            case "restore":
                return await RestoreAsync(sp, options, output);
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
                      create-admin --username <name> [--email <email>] [--display-name <name>] [--password-stdin]
                          Creates an Administrator account. The password is prompted for (not echoed),
                          or read from the first line of standard input with --password-stdin.
                          Refuses if an administrator already exists unless --additional is given.
                      migrate        Applies database migrations and exits.
                      backup [--out <file.db>]
                          Writes a consistent copy of the live database (safe while the site is running).
                          Default: <data directory>/backups/pantrygo-<UTC timestamp>.db
                          With --out <file.zip> it writes the same ZIP as Admin > Backup & Restore > Download.
                      restore --file <backup.zip | name of a file in the backups folder> [--yes]
                          Offline restore: STOP THE SITE (app pool) FIRST. Validates the backup, shows what will
                          be replaced, saves the current database as backups/pre-restore-<timestamp>.db, restores,
                          applies migrations and rolls back automatically on failure. Needs --yes to proceed.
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

    private static async Task<int> BackupAsync(AppDbContext db, Dictionary<string, string?> options, TextWriter output)
    {
        var source = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;
        var target = options.GetValueOrDefault("out");
        if (string.IsNullOrWhiteSpace(target))
        {
            var dir = Path.Combine(Path.GetDirectoryName(source)!, "backups");
            Directory.CreateDirectory(dir);
            target = Path.Combine(dir, $"pantrygo-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");
        }
        target = Path.GetFullPath(target);
        if (File.Exists(target))
        {
            output.WriteLine($"Refusing to overwrite existing file {target}.");
            return 1;
        }
        var check = await SqliteBackup.CopyToNewFileAsync(source, target);
        output.WriteLine($"Backup written to {target} (integrity_check: {check}).");
        return check == "ok" ? 0 : 1;
    }

    private static async Task<int> BackupZipAsync(IServiceProvider sp, string target, TextWriter output)
    {
        target = Path.GetFullPath(target);
        if (File.Exists(target)) { output.WriteLine($"Refusing to overwrite existing file {target}."); return 1; }
        await using (var f = File.Create(target))
            await sp.GetRequiredService<PantryGo.Web.Services.BackupService>().WriteBackupZipAsync(f, "command line");
        output.WriteLine($"Backup ZIP written to {target}.");
        return 0;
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
        if (inspection.Manifest is { } m) output.WriteLine($"Backup created {m.CreatedUtc:yyyy-MM-dd HH:mm} UTC by {m.CreatedBy ?? "?"} (PantryGo {m.AppVersion ?? "?"}).");
        output.WriteLine("                     now  ->  after restore");
        foreach (var (t, label) in PantryGo.Web.Services.BackupService.CountedTables)
            output.WriteLine($"  {label,-20} {inspection.CurrentCounts.GetValueOrDefault(t),5}  ->  {inspection.BackupCounts.GetValueOrDefault(t)}");
        foreach (var n in inspection.Notes) output.WriteLine("  note: " + n);
        if (!options.ContainsKey("yes"))
        {
            svc.DeleteStaged(inspection.Token);
            output.WriteLine("Validation passed. Stop the site, then re-run with --yes to replace the current database.");
            return 1;
        }
        var result = await svc.RestoreAsync(inspection.Token!, null, "command line");
        output.WriteLine(result.Message);
        return result.Success ? 0 : 1;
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
            if (await BackupAsync(db, new Dictionary<string, string?>(), output) != 0)
            {
                output.WriteLine("Backup failed; import cancelled.");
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

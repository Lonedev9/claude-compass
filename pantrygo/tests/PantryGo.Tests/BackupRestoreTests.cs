using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Infrastructure;
using PantryGo.Web.Services;

namespace PantryGo.Tests;

/// <summary>
/// Logical backup and restore against SQL Server. Each test gets its own app and database because restores replace
/// everything.
/// </summary>
public class BackupRestoreTests
{
    internal static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    internal static string LegacyZipPath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "legacy-sqlite-backup.zip");
    internal const string LegacyAdminPassword = "LegacyAdm1nPassword"; // test-only account inside the fixture

    private static async Task<AppFactory> NewApp(bool seed = true)
    {
        var f = new AppFactory();
        if (seed) await f.SeedAsync();
        else _ = f.Services; // starts the site: migrations and roles
        return f;
    }

    private static async Task<T> Db<T>(AppFactory f, Func<AppDbContext, Task<T>> q)
    {
        using var scope = f.Services.CreateScope();
        return await q(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static Task<int> Rooms(AppFactory f) => Db(f, db => db.Rooms.CountAsync());

    private static async Task<int> AddRoom(AppFactory f, string name)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var r = await db.Rooms.FirstAsync();
        var room = new Room { Name = name, FloorId = r.FloorId, PantryId = r.PantryId, LocationType = LocationType.Desk };
        db.Rooms.Add(room);
        await db.SaveChangesAsync();
        return room.Id;
    }

    private static async Task<byte[]> DownloadBackup(HttpClient c)
    {
        var res = await c.GetAsync("/Admin/Backup/Download");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/zip", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadAsByteArrayAsync();
    }

    internal static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (n, d) in entries) using (var s = z.CreateEntry(n).Open()) s.Write(d);
        return ms.ToArray();
    }

    internal static List<(string Name, byte[] Data)> Entries(byte[] zip)
    {
        using var z = new ZipArchive(new MemoryStream(zip));
        return z.Entries.Select(e => { using var s = e.Open(); using var m = new MemoryStream(); s.CopyTo(m); return (e.FullName, m.ToArray()); }).ToList();
    }

    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>Changes one table file (and, unless <paramref name="keepManifest"/>, updates its checksum and row count).</summary>
    private static byte[] EditTable(byte[] zip, string table, Action<JsonObject> edit, bool keepManifest = false, Action<JsonObject>? editManifest = null)
    {
        var entries = Entries(zip);
        var file = $"data/{table}.json";
        var i = entries.FindIndex(e => e.Name == file);
        var node = JsonNode.Parse(entries[i].Data)!.AsObject();
        edit(node);
        var data = Encoding.UTF8.GetBytes(node.ToJsonString());
        entries[i] = (file, data);
        var mi = entries.FindIndex(e => e.Name == "manifest.json");
        var manifest = JsonNode.Parse(entries[mi].Data)!.AsObject();
        if (!keepManifest)
            foreach (var t in manifest["tables"]!.AsArray())
                if ((string?)t!["name"] == table) { t["sha256"] = Sha(data); t["rows"] = node["rows"]!.AsArray().Count; }
        editManifest?.Invoke(manifest);
        entries[mi] = ("manifest.json", Encoding.UTF8.GetBytes(manifest.ToJsonString()));
        return Zip([.. entries]);
    }

    private static byte[] EditManifest(byte[] zip, Action<JsonObject> edit) => EditTable(zip, "Rooms", _ => { }, editManifest: edit);

    private static int Col(JsonObject table, string name) => table["columns"]!.AsArray().Select(c => (string)c!).ToList().IndexOf(name);

    private static async Task<RestoreInspection> Inspect(AppFactory f, byte[] zip)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BackupService>().InspectZipAsync(new MemoryStream(zip), "test.zip");
    }

    private static async Task<RestoreResult> Restore(AppFactory f, byte[] zip)
    {
        using var scope = f.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<BackupService>();
        var inspection = await svc.InspectZipAsync(new MemoryStream(zip), "b.zip");
        Assert.True(inspection.IsValid, string.Join(" ", inspection.Errors));
        return await svc.RestoreAsync(inspection.Token!, null, "test");
    }

    [DbFact]
    public async Task Backup_zip_is_a_logical_snapshot_with_a_checksum_per_table()
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var zip = await DownloadBackup(c);
        var entries = Entries(zip);
        Assert.Contains(entries, e => e.Name == "manifest.json");
        Assert.DoesNotContain(entries, e => e.Name.Contains("DataProtectionKeys") || e.Name.EndsWith(".db") || e.Name.Contains("keys"));
        var m = JsonSerializer.Deserialize<BackupManifest>(entries.Single(e => e.Name == "manifest.json").Data, Camel)!;
        Assert.Equal("pantrygo-backup", m.Format);
        Assert.Equal(2, m.FormatVersion);
        Assert.Equal("SqlServer", m.Provider);
        Assert.False(m.IncludesDataProtectionKeys);
        foreach (var t in m.Tables)
        {
            var data = entries.Single(e => e.Name == t.File).Data;
            Assert.Equal(Sha(data), t.Sha256);
            Assert.Equal(t.Rows, JsonNode.Parse(data)!["rows"]!.AsArray().Count);
        }
        Assert.Equal(entries.Count - 1, m.Tables.Count);
        Assert.Equal(await Rooms(f), m.Counts["Rooms"]);
        Assert.Equal(2, m.Counts["AspNetUsers"]);
        Assert.Contains(m.Migrations, x => x.EndsWith("_InitialSqlServer"));
        var inspection = await Inspect(f, zip);
        Assert.True(inspection.IsValid, string.Join(" ", inspection.Errors));
    }

    [DbFact]
    public async Task Restore_over_http_requires_confirmation_and_replaces_data()
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var before = await Rooms(f);
        var zip = await DownloadBackup(c);
        await AddRoom(f, "Added after backup");
        Assert.Equal(before + 1, await Rooms(f));

        var token = await Http.TokenFrom(c, "/Admin/Backup");
        var confirm = await Http.PostFile(c, "/Admin/Backup/Upload", "backup", zip, "b.zip", token);
        var html = await confirm.Content.ReadAsStringAsync();
        Assert.Contains("Confirm restore", html);
        Assert.Contains("restore-compare", html);
        Assert.Equal(before + 1, await Rooms(f)); // validation does not touch the live database

        var stagedToken = Http.Hidden(html, "token");
        var noConfirm = await Http.PostForm(c, "/Admin/Backup/Restore", Http.Token(html), new() { ["token"] = stagedToken, ["confirmText"] = "restore" });
        Assert.Contains("type RESTORE", await noConfirm.Content.ReadAsStringAsync());
        Assert.Equal(before + 1, await Rooms(f));

        var res = await Http.PostForm(c, "/Admin/Backup/Restore", Http.Token(html), new() { ["token"] = stagedToken, ["confirmText"] = "RESTORE", ["understand"] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(before, await Rooms(f));
        var index = await (await c.GetAsync("/Admin/Backup")).Content.ReadAsStringAsync(); // admin still signed in
        Assert.Contains("Restore complete", index);
        Assert.Contains("Full SQL Server backups", index);
        Assert.DoesNotContain("restore-blocked", index); // the test login is db_owner-equivalent
        var pre = Regex.Match(index, "pre-restore-[0-9-]+\\.zip").Value;
        Assert.NotEmpty(pre);
        using var scope = f.Services.CreateScope();
        var undo = await scope.ServiceProvider.GetRequiredService<BackupService>().InspectServerBackupAsync(pre);
        Assert.True(undo.IsValid, string.Join(" ", undo.Errors));
        Assert.Equal(before + 1, undo.BackupCounts["Rooms"]);
        scope.ServiceProvider.GetRequiredService<BackupService>().DeleteStaged(undo.Token);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Admin/Rooms")).StatusCode);
    }

    [DbFact]
    public async Task Restore_into_a_new_database_keeps_ids_passwords_and_continues_numbering()
    {
        await using var a = await NewApp();
        var c = await Http.SignIn(a, "admin", AppFactory.AdminPassword);
        // Make a gap in the IDs: QR codes contain room IDs, so they must survive exactly.
        var gone = await AddRoom(a, "Deleted room");
        var kept = await AddRoom(a, "Kept room with ID after a gap");
        await Db(a, db => db.Rooms.Where(r => r.Id == gone).ExecuteDeleteAsync());
        var expected = await Db(a, db => db.Rooms.OrderBy(r => r.Id).Select(r => r.Id + ":" + r.Name).ToListAsync());
        var zip = await DownloadBackup(c);

        await using var b = await NewApp(seed: false);
        var result = await Restore(b, zip);
        Assert.True(result.Success, result.Message);
        Assert.True(File.Exists(result.PreRestoreBackup)); // a safety backup is taken even of an empty database
        Assert.Equal(expected, await Db(b, db => db.Rooms.OrderBy(r => r.Id).Select(r => r.Id + ":" + r.Name).ToListAsync()));

        // New rows continue after the highest restored ID (identity seed moved by the bulk copy).
        var next = await AddRoom(b, "New after restore");
        Assert.True(next > kept, $"new id {next} should be above {kept}");
        // Password hashes were kept: the same password signs in on the new database.
        await Http.SignIn(b, "admin", AppFactory.AdminPassword);
        await Http.SignIn(b, "staff", AppFactory.StaffPassword);
    }

    [DbFact]
    public async Task Damaged_incompatible_and_unsafe_backups_are_rejected()
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var zip = await DownloadBackup(c);
        var entries = Entries(zip);
        var manifest = entries.Single(e => e.Name == "manifest.json").Data;

        async Task Rejected(byte[] file, string expected)
        {
            var r = await Inspect(f, file);
            Assert.False(r.IsValid, "expected rejection: " + expected);
            Assert.True(r.Errors.Any(e => e.Contains(expected, StringComparison.OrdinalIgnoreCase)), $"expected '{expected}' in: {string.Join(" | ", r.Errors)}");
        }

        await Rejected(Encoding.UTF8.GetBytes("this is not a zip"), "not a valid ZIP");
        await Rejected(zip[..(zip.Length / 2)], "not a valid ZIP"); // truncated download
        await Rejected(Zip([.. entries, ("../evil.txt", [1])]), "unexpected entries");
        await Rejected(Zip([.. entries, ("keys/key.xml", [1])]), "unexpected entries");
        await Rejected(Zip([.. entries.Where(e => e.Name != "manifest.json")]), "manifest.json is missing");
        await Rejected(Zip([.. entries.Where(e => e.Name != "data/Rooms.json")]), "data/Rooms.json is missing");
        await Rejected(EditTable(zip, "Rooms", t => t["rows"]!.AsArray().RemoveAt(0), keepManifest: true), "checksum");
        await Rejected(EditTable(zip, "Rooms", t => t["rows"]!.AsArray().RemoveAt(0), editManifest: m =>
            m["tables"]!.AsArray().First(x => (string?)x!["name"] == "Rooms")!["rows"] = 99), "rows but the manifest says");
        await Rejected(EditManifest(zip, m => m["migrations"]!.AsArray().Add("29991231000000_FromTheFuture")), "newer version");
        await Rejected(EditManifest(zip, m => m["format"] = "other"), "not a PantryGo backup manifest");
        await Rejected(EditManifest(zip, m => m["formatVersion"] = 3), "not supported");
        await Rejected(EditTable(zip, "Seats", t => { foreach (var r in t["rows"]!.AsArray()) r![Col(t, "RoomId")] = 999999; }), "refer to a missing Rooms");
        await Rejected(EditTable(zip, "Rooms", t => t["rows"]![0]![Col(t, "Name")] = null), "Name is empty but required");
        await Rejected(EditTable(zip, "Rooms", t => t["rows"]![0]![Col(t, "Name")] = new string('x', 5000)), "longer than");
        await Rejected(EditTable(zip, "Rooms", t => t["rows"]!.AsArray().Add(t["rows"]![0]!.DeepClone())), "duplicate key");
        await Rejected(EditTable(zip, "Rooms", t => t["columns"]!.AsArray().Add("FutureColumn")), "newer version");
        await Rejected(EditTable(zip, "Rooms", t => t["rows"]![0]![Col(t, "CreatedAtUtc")] = "not a date"), "invalid value");

        // Nothing was staged or changed.
        Assert.Equal(await Rooms(f), JsonSerializer.Deserialize<BackupManifest>(manifest, Camel)!.Counts["Rooms"]);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(f.DataDir, "staging"), "restore-*"));

        // Over HTTP the errors are listed and nothing changes.
        var token = await Http.TokenFrom(c, "/Admin/Backup");
        var bad = EditTable(zip, "Rooms", t => t["rows"]!.AsArray().RemoveAt(0), keepManifest: true);
        var page = await (await Http.PostFile(c, "/Admin/Backup/Upload", "backup", bad, "bad.zip", token)).Content.ReadAsStringAsync();
        Assert.Contains("restore-errors", page);
        Assert.Contains("Nothing was changed", page);
    }

    [DbFact]
    public async Task Oversized_backup_is_rejected_before_unpacking()
    {
        await using var f = await NewApp(seed: false);
        await using var small = f.WithWebHostBuilder(b => b.UseSetting("PantryGo:MaxBackupUploadMegabytes", "1"));
        using var scope = small.Services.CreateScope();
        var big = Zip(("manifest.json", "{}"u8.ToArray()), ("data/Rooms.json", RandomNumberGenerator.GetBytes(1536 * 1024)));
        var r = await scope.ServiceProvider.GetRequiredService<BackupService>().InspectZipAsync(new MemoryStream(big), "big.zip");
        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("1 MB limit"));
    }

    [DbTheory]
    [InlineData("after-delete")]
    [InlineData("after-table:Rooms")]
    [InlineData("before-commit")]
    public async Task Failed_restore_rolls_back_in_one_transaction(string failAt)
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var zip = await DownloadBackup(c);
        await AddRoom(f, "Must survive a failed restore");
        var expected = await Db(f, db => db.Rooms.OrderBy(r => r.Id).Select(r => r.Id + ":" + r.Name).ToListAsync());
        var users = await Db(f, db => db.Users.CountAsync());

        f.Services.GetRequiredService<RestoreHooks>().OnStep = step => step == failAt ? throw new IOException("simulated failure") : Task.CompletedTask;
        RestoreResult result;
        try { result = await Restore(f, zip); }
        finally { f.Services.GetRequiredService<RestoreHooks>().OnStep = null; }
        Assert.False(result.Success);
        Assert.Contains("rolled back", result.Message);
        Assert.True(File.Exists(result.PreRestoreBackup));
        Assert.Equal(expected, await Db(f, db => db.Rooms.OrderBy(r => r.Id).Select(r => r.Id + ":" + r.Name).ToListAsync()));
        Assert.Equal(users, await Db(f, db => db.Users.CountAsync()));
        Assert.False(f.Services.GetRequiredService<MaintenanceGate>().IsActive);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Admin/Rooms")).StatusCode);
        // A later restore still works.
        var ok = await Restore(f, zip);
        Assert.True(ok.Success, ok.Message);
    }

    [DbFact]
    public async Task Requests_get_503_while_a_restore_holds_the_gate()
    {
        await using var f = await NewApp(seed: false);
        var gate = f.Services.GetRequiredService<MaintenanceGate>();
        Assert.True(gate.TryBegin("someone-else"));
        try
        {
            var res = await f.Client().GetAsync("/");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
            Assert.True(res.Headers.Contains("Retry-After"));
            Assert.False(gate.TryBegin("second"));
        }
        finally { gate.End("someone-else"); }
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, (await f.Client().GetAsync("/")).StatusCode);
    }

    [DbFact]
    public async Task Legacy_sqlite_backup_from_the_previous_version_restores_into_sql_server()
    {
        await using var f = await NewApp();
        var zip = await File.ReadAllBytesAsync(LegacyZipPath);
        var legacyManifest = JsonSerializer.Deserialize<BackupManifest>(Entries(zip).Single(e => e.Name == "manifest.json").Data, Camel)!;
        Assert.Equal(1, legacyManifest.FormatVersion);

        var inspection = await Inspect(f, zip);
        Assert.True(inspection.IsValid, string.Join(" ", inspection.Errors));
        Assert.Contains("SQLite", inspection.Kind);
        foreach (var (table, count) in legacyManifest.Counts)
            Assert.Equal(count, inspection.BackupCounts[table]);
        using (var scope = f.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<BackupService>().DeleteStaged(inspection.Token);

        var result = await Restore(f, zip);
        Assert.True(result.Success, result.Message);
        await AssertLegacyDataAsync(new SqlConnectionStringBuilder(f.ConnectionString).ConnectionString, legacyManifest);
        // The old account and its password hash came across.
        var c = await Http.SignIn(f, "legacyadmin", LegacyAdminPassword);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Admin/Rooms")).StatusCode);
        // A damaged SQLite database inside a legacy ZIP is refused.
        var entries = Entries(zip);
        var db = entries.Single(e => e.Name == "pantrygo.db").Data.ToArray();
        db[^100] ^= 0xFF;
        var r = await Inspect(f, Zip([.. entries.Where(e => e.Name != "pantrygo.db"), ("pantrygo.db", db)]));
        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("checksum"));
    }

    /// <summary>Checks the data of the legacy fixture in a SQL Server database (used by the restore and CLI transfer tests).</summary>
    internal static async Task AssertLegacyDataAsync(string cs, BackupManifest legacyManifest, bool ordersIncluded = true)
    {
        foreach (var (table, count) in legacyManifest.Counts)
        {
            var expected = !ordersIncluded && table == "Orders" ? 0 : count;
            Assert.Equal(expected, Convert.ToInt64(await TestSql.ScalarAsync(cs, $"SELECT COUNT_BIG(*) FROM [{table}]")));
        }
        // IDs kept: the room the branded QR image belongs to, and the image bytes themselves.
        Assert.Equal(2, await TestSql.ScalarAsync(cs, "SELECT RoomId FROM LocationQrImages"));
        Assert.Equal("room-2.png", await TestSql.ScalarAsync(cs, "SELECT OriginalFileName FROM LocationQrImages"));
        var png = (byte[])(await TestSql.ScalarAsync(cs, "SELECT Data FROM MenuItemImages WHERE MenuItemId = 3"))!;
        Assert.True(png.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        if (ordersIncluded)
        {
            Assert.Equal(5, await TestSql.ScalarAsync(cs, "SELECT COUNT(*) FROM OrderItemModifiers"));
        }
        Assert.Equal("Reception – الاستقبال", await TestSql.ScalarAsync(cs, "SELECT Name FROM Rooms WHERE Id = 3")); // Unicode kept (nvarchar)
        // Case-insensitive lookups work on the transferred text (column collation).
        Assert.Equal(1, await TestSql.ScalarAsync(cs, "SELECT COUNT(*) FROM MenuItems WHERE Name = 'still water'"));
    }
}

/// <summary>Restores and transfers need ALTER (to keep IDs); a database user without it gets a clear message and no change.</summary>
public class SqlPermissionTests
{
    [DbFact]
    public async Task Read_write_user_can_back_up_but_restore_is_refused_with_a_clear_message()
    {
        await using var f = new AppFactory();
        await f.SeedAsync();
        var login = "pgtest_rw_" + Guid.NewGuid().ToString("N")[..8];
        var password = "Aa1!" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)); // generated per run, never stored
        await TestSql.ExecAsync(TestSql.Master(f.ConnectionString), $"CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF");
        try
        {
            await TestSql.ExecAsync(f.ConnectionString, $"CREATE USER [{login}] FOR LOGIN [{login}]; ALTER ROLE db_datareader ADD MEMBER [{login}]; ALTER ROLE db_datawriter ADD MEMBER [{login}];");
            var limited = new SqlConnectionStringBuilder(f.ConnectionString) { UserID = login, Password = password }.ConnectionString;
            await using var app = f.WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:PantryGo", limited));
            var c = app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
            var page = await (await c.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
            var login1 = await c.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
                { ["UserName"] = "admin", ["Password"] = AppFactory.AdminPassword, ["__RequestVerificationToken"] = Http.Token(page) }));
            Assert.Equal(HttpStatusCode.Redirect, login1.StatusCode);

            // Logical backup needs only SELECT.
            var zip = await (await c.GetAsync("/Admin/Backup/Download")).Content.ReadAsByteArrayAsync();
            Assert.True(zip.Length > 1000);
            var index = await (await c.GetAsync("/Admin/Backup")).Content.ReadAsStringAsync();
            Assert.Contains("restore-blocked", index);
            Assert.Contains("not db_owner", index);

            using var scope = app.Services.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<BackupService>();
            var caps = await svc.CapabilitiesAsync();
            Assert.False(caps.CanRestore);
            Assert.False(caps.IsDbOwner);
            Assert.False(caps.CanAlterSchema);
            Assert.Contains(caps.MissingRestorePermissions, p => p.Contains("ALTER"));
            var inspection = await svc.InspectZipAsync(new MemoryStream(zip), "b.zip");
            Assert.False(inspection.IsValid);
            Assert.Contains(inspection.Errors, e => e.Contains("lacks permissions"));
            Assert.Equal(2L, Convert.ToInt64(await TestSql.ScalarAsync(f.ConnectionString, "SELECT COUNT(*) FROM AspNetUsers")));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            try { await TestSql.ExecAsync(TestSql.Master(f.ConnectionString), $"DROP LOGIN [{login}]"); } catch (SqlException) { }
        }
    }
}

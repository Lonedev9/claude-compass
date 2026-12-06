using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using PantryGo.Web.Services;

namespace PantryGo.Tests;

/// <summary>
/// Runs the real PantryGo.Web executable's maintenance commands, as an administrator would from their own computer
/// against the hosted SQL Server database.
/// </summary>
public sealed class CliTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pantrygo-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _cs = TestSql.Server is null ? "" : TestSql.NewDatabase("cli");

    private async Task<(int Code, string Output)> Run(string stdin, params string[] args) => await RunWith(_cs, stdin, args);

    private async Task<(int Code, string Output)> RunWith(string? cs, string stdin, params string[] args)
    {
        var dll = typeof(Program).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(dll)!,
        };
        psi.ArgumentList.Add(dll);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PantryGo__DataDirectory"] = _dir;
        psi.Environment["DOTNET_ENVIRONMENT"] = "Production";
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        psi.Environment["PANTRYGO_SECRETS_FILE"] = Path.Combine(_dir, "no-secrets.json");
        if (cs is null) psi.Environment.Remove("ConnectionStrings__PantryGo");
        else psi.Environment["ConnectionStrings__PantryGo"] = cs;
        using var p = Process.Start(psi)!;
        await p.StandardInput.WriteAsync(stdin);
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await p.WaitForExitAsync(cts.Token);
        return (p.ExitCode, await stdout + await stderr);
    }

    private Task<object?> Scalar(string sql) => TestSql.ScalarAsync(_cs, sql);

    [DbFact]
    public async Task Create_admin_enforces_policy_and_refuses_a_second_admin()
    {
        Assert.Equal(0, (await Run("", "migrate")).Code);
        var weak = await Run("short\n", "create-admin", "--username", "boss", "--email", "boss@example.test", "--password-stdin");
        Assert.NotEqual(0, weak.Code);
        Assert.Contains("at least 12 characters", weak.Output);

        var missing = await Run("", "create-admin", "--email", "boss@example.test", "--password-stdin");
        Assert.NotEqual(0, missing.Code);

        var ok = await Run("C0rrectHorseBattery\n", "create-admin", "--username", "boss", "--email", "boss@example.test", "--password-stdin");
        Assert.True(ok.Code == 0, ok.Output);
        Assert.DoesNotContain("C0rrectHorseBattery", ok.Output);
        Assert.DoesNotContain(new SqlConnectionStringBuilder(_cs).Password, ok.Output); // the header names server and database only
        Assert.Contains("database '" + new SqlConnectionStringBuilder(_cs).InitialCatalog + "'", ok.Output);

        var second = await Run("An0therStrongPass\n", "create-admin", "--username", "boss2", "--email", "b2@example.test", "--password-stdin");
        Assert.NotEqual(0, second.Code);
        Assert.Contains("already exists", second.Output);

        var additional = await Run("An0therStrongPass\n", "create-admin", "--username", "boss2", "--password-stdin", "--additional");
        Assert.True(additional.Code == 0, additional.Output);

        var hash = (string)(await Scalar("SELECT PasswordHash FROM AspNetUsers WHERE UserName = 'boss'"))!;
        Assert.DoesNotContain("C0rrectHorseBattery", hash);
    }

    [DbFact]
    public async Task Create_admin_script_produces_sql_that_creates_a_working_admin_once()
    {
        Assert.Equal(0, (await Run("", "migrate")).Code);
        var script = Path.Combine(_dir, "admin.sql");
        var weak = await RunWith(null, "short\n", "create-admin-script", "--username", "owner", "--out", script, "--password-stdin");
        Assert.NotEqual(0, weak.Code);
        Assert.False(File.Exists(script));

        // Needs no database connection: it can be generated anywhere and run in the host's SQL tool.
        var r = await RunWith(null, "Scr1ptedAdminPass\n", "create-admin-script", "--username", "owner", "--email", "owner@example.test", "--out", script, "--password-stdin");
        Assert.True(r.Code == 0, r.Output);
        var sql = await File.ReadAllTextAsync(script);
        Assert.DoesNotContain("Scr1ptedAdminPass", sql);
        Assert.DoesNotContain("Scr1ptedAdminPass", r.Output);
        Assert.Contains("Delete this file", sql);
        Assert.Equal(1, (await RunWith(null, "x\n", "create-admin-script", "--username", "owner", "--out", script, "--password-stdin")).Code); // no overwrite

        await TestSql.ExecAsync(_cs, sql);
        Assert.Equal(1, await Scalar("SELECT COUNT(*) FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId JOIN AspNetUsers u ON u.Id = ur.UserId WHERE r.Name = 'Admin' AND u.UserName = 'owner'"));
        // Running it again changes nothing (an administrator exists now).
        var again = await Assert.ThrowsAsync<SqlException>(() => TestSql.ExecAsync(_cs, sql));
        Assert.Contains("already exists", again.Message);
        Assert.Equal(1, await Scalar("SELECT COUNT(*) FROM AspNetUsers"));

        // The generated hash works with the real sign-in.
        await using var app = new AppFactory();
        await using var web = app.WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:PantryGo", _cs));
        var c = web.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var page = await (await c.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var login = await c.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["UserName"] = "owner", ["Password"] = "Scr1ptedAdminPass", ["__RequestVerificationToken"] = Http.Token(page) }));
        Assert.Equal(System.Net.HttpStatusCode.Redirect, login.StatusCode);
    }

    [DbFact]
    public async Task Seed_demo_requires_confirmation_and_backup_produces_a_valid_zip()
    {
        var unconfirmed = await Run("", "seed-demo");
        Assert.NotEqual(0, unconfirmed.Code);
        var seeded = await Run("", "seed-demo", "--yes");
        Assert.True(seeded.Code == 0, seeded.Output);

        var target = Path.Combine(_dir, "copy.zip");
        var backup = await Run("", "backup", "--out", target);
        Assert.True(backup.Code == 0, backup.Output);
        Assert.Equal(1, (await Run("", "backup", "--out", target)).Code); // never overwrites
        using var z = ZipFile.OpenRead(target);
        var m = JsonSerializer.Deserialize<BackupManifest>(z.GetEntry("manifest.json")!.Open(), BackupRestoreTests.Camel)!;
        Assert.True(m.Counts["MenuItems"] > 0);

        var server = await Run("", "backup");
        Assert.True(server.Code == 0, server.Output);
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "backups"), "pantrygo-*.zip"));

        var check = await Run("", "check-db");
        Assert.True(check.Code == 0, check.Output);
        Assert.Contains("Schema: up to date", check.Output);
        Assert.Contains("In-app restore and transfer-sqlite (keep IDs): allowed", check.Output);

        // restore without --yes validates only.
        var dry = await Run("", "restore", "--file", target);
        Assert.Equal(1, dry.Code);
        Assert.Contains("Validation passed", dry.Output);
        await TestSql.ExecAsync(_cs, "DELETE FROM OrderItemModifiers; DELETE FROM OrderItems; DELETE FROM Orders;");
        var real = await Run("", "restore", "--file", target, "--yes");
        Assert.True(real.Code == 0, real.Output);
        Assert.Contains("Restore complete", real.Output);
    }

    [DbFact]
    public async Task Transfer_sqlite_moves_legacy_data_into_an_empty_database_only()
    {
        var zip = BackupRestoreTests.LegacyZipPath;
        var legacy = JsonSerializer.Deserialize<BackupManifest>(ZipFile.OpenRead(zip).GetEntry("manifest.json")!.Open(), BackupRestoreTests.Camel)!;
        var dbFile = Path.Combine(_dir, "pantrygo.db");
        Directory.CreateDirectory(_dir);
        using (var z = ZipFile.OpenRead(zip)) z.GetEntry("pantrygo.db")!.ExtractToFile(dbFile);

        var dry = await Run("", "transfer-sqlite", "--source", dbFile);
        Assert.Equal(1, dry.Code);
        Assert.Contains("Validation passed", dry.Output);
        Assert.Contains("Order history is not included", dry.Output);
        Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM Rooms"));

        var real = await Run("", "transfer-sqlite", "--source", dbFile, "--include-orders", "--yes");
        Assert.True(real.Code == 0, real.Output);
        Assert.Contains("Verified: row counts", real.Output);
        await BackupRestoreTests.AssertLegacyDataAsync(_cs, legacy);

        // Never into a database that already has data.
        var again = await Run("", "transfer-sqlite", "--source", zip, "--yes");
        Assert.Equal(1, again.Code);
        Assert.Contains("already contains data", again.Output);
        Assert.Equal(4, await Scalar("SELECT COUNT(*) FROM Orders"));
    }

    [DbFact]
    public async Task Transfer_sqlite_from_a_backup_zip_without_orders()
    {
        var legacy = JsonSerializer.Deserialize<BackupManifest>(ZipFile.OpenRead(BackupRestoreTests.LegacyZipPath).GetEntry("manifest.json")!.Open(), BackupRestoreTests.Camel)!;
        var r = await Run("", "transfer-sqlite", "--source", BackupRestoreTests.LegacyZipPath, "--yes");
        Assert.True(r.Code == 0, r.Output);
        await BackupRestoreTests.AssertLegacyDataAsync(_cs, legacy, ordersIncluded: false);
    }

    [Fact]
    public async Task Help_lists_commands_and_needs_no_database()
    {
        var (code, output) = await RunWith(null, "", "help");
        Assert.Equal(0, code);
        foreach (var cmd in new[] { "create-admin", "create-admin-script", "check-db", "backup", "restore", "transfer-sqlite" })
            Assert.Contains(cmd, output);
    }

    [Fact]
    public async Task Missing_or_sqlite_connection_string_is_explained_without_secrets()
    {
        var none = await RunWith(null, "", "check-db");
        Assert.NotEqual(0, none.Code);
        Assert.Contains("No database connection string is configured", none.Output);
        var sqlite = await RunWith("Data Source=pantrygo.db", "", "check-db");
        Assert.NotEqual(0, sqlite.Code);
        Assert.Contains("SQLite", sqlite.Output);
    }

    [DbFact]
    public async Task Wrong_password_is_reported_without_echoing_it()
    {
        var bad = new SqlConnectionStringBuilder(_cs) { Password = "Wr0ngPassword-not-real", ConnectTimeout = 5 }.ConnectionString;
        var sw = Stopwatch.StartNew();
        var r = await RunWith(bad, "", "check-db");
        Assert.NotEqual(0, r.Code);
        Assert.Contains("Login failed", r.Output);
        Assert.DoesNotContain("Wr0ngPassword-not-real", r.Output);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"took {sw.Elapsed}: a login failure must not be retried for a minute");
    }

    [DbFact]
    public async Task Import_dataverse_backs_up_first_and_leaves_accounts_alone()
    {
        var admin = await Run("Str0ngPassword123\nStr0ngPassword123\n", "create-admin", "--username", "boss", "--password-stdin");
        Assert.True(admin.Code == 0, admin.Output);
        // SYNTHETIC test rows in the Configuration Migration Tool layout (not real menu data).
        var src = Path.Combine(_dir, "src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "data.xml"), """
            <entities><entity name="cr844_menucategory"><records>
              <record id="6f1c2a52-0000-4000-8000-000000000001"><field name="cr844_menucategory" value="Synthetic Category" /><field name="cr844_menucategory_id" value="0004" /><field name="cr844_isactive" value="True" /></record>
            </records></entity></entities>
            """);

        var dry = await Run("", "import-dataverse", "--source", src, "--dry-run");
        Assert.True(dry.Code == 0, dry.Output);
        Assert.Contains("Nothing was written", dry.Output);
        Assert.False(Directory.Exists(Path.Combine(_dir, "backups")));

        var real = await Run("", "import-dataverse", "--source", src);
        Assert.True(real.Code == 0, real.Output);
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "backups"), "pantrygo-*.zip"));
        Assert.Equal("Synthetic Category", await Scalar("SELECT Name FROM MenuCategories WHERE Id = 4")); // explicit ID kept (IDENTITY_INSERT)
        Assert.Equal(1, await Scalar("SELECT COUNT(*) FROM AspNetUsers WHERE UserName = 'boss'"));
        // New categories created afterwards continue after the imported ID.
        await TestSql.ExecAsync(_cs, "INSERT INTO MenuCategories (Name, IsActive, CreatedAtUtc) VALUES (N'After import', 1, SYSUTCDATETIME())");
        Assert.True(Convert.ToInt32(await Scalar("SELECT Id FROM MenuCategories WHERE Name = N'After import'")) > 4);

        var missing = await Run("", "import-dataverse");
        Assert.NotEqual(0, missing.Code);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // xUnit 2 calls IAsyncLifetime.DisposeAsync (not IAsyncDisposable) on test classes.
    public async Task DisposeAsync()
    {
        if (TestSql.Server is not null) await TestSql.DropAsync(_cs);
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

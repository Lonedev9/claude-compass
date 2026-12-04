using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace PantryGo.Tests;

/// <summary>Runs the real PantryGo.Web executable's maintenance commands, as an operator would on the server.</summary>
public sealed class CliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pantrygo-cli-" + Guid.NewGuid().ToString("N"));

    private async Task<(int Code, string Output)> Run(string stdin, params string[] args)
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
        using var p = Process.Start(psi)!;
        await p.StandardInput.WriteAsync(stdin);
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await p.WaitForExitAsync(cts.Token);
        return (p.ExitCode, await stdout + await stderr);
    }

    [Fact]
    public async Task Create_admin_enforces_policy_and_refuses_a_second_admin()
    {
        var weak = await Run("short\n", "create-admin", "--username", "boss", "--email", "boss@example.test", "--password-stdin");
        Assert.NotEqual(0, weak.Code);
        Assert.Contains("at least 12 characters", weak.Output);

        var missing = await Run("", "create-admin", "--email", "boss@example.test", "--password-stdin");
        Assert.NotEqual(0, missing.Code);

        var ok = await Run("C0rrectHorseBattery\n", "create-admin", "--username", "boss", "--email", "boss@example.test", "--password-stdin");
        Assert.True(ok.Code == 0, ok.Output);
        Assert.DoesNotContain("C0rrectHorseBattery", ok.Output);

        var second = await Run("An0therStrongPass\n", "create-admin", "--username", "boss2", "--email", "b2@example.test", "--password-stdin");
        Assert.NotEqual(0, second.Code);
        Assert.Contains("already exists", second.Output);

        var additional = await Run("An0therStrongPass\n", "create-admin", "--username", "boss2", "--password-stdin", "--additional"); // email optional
        Assert.True(additional.Code == 0, additional.Output);

        // Password is stored hashed, never in clear text.
        await using var db = new SqliteConnection($"Data Source={Path.Combine(_dir, "pantrygo.db")};Pooling=False");
        await db.OpenAsync();
        var cmd = db.CreateCommand();
        cmd.CommandText = "select PasswordHash from AspNetUsers where UserName = 'boss'";
        var hash = (string)(await cmd.ExecuteScalarAsync())!;
        Assert.DoesNotContain("C0rrectHorseBattery", hash);
    }

    [Fact]
    public async Task Seed_demo_requires_confirmation_and_backup_produces_a_valid_copy()
    {
        var unconfirmed = await Run("", "seed-demo");
        Assert.NotEqual(0, unconfirmed.Code);
        var seeded = await Run("", "seed-demo", "--yes");
        Assert.True(seeded.Code == 0, seeded.Output);

        var target = Path.Combine(_dir, "copy.db");
        var backup = await Run("", "backup", "--out", target);
        Assert.True(backup.Code == 0, backup.Output);
        Assert.Contains("integrity_check: ok", backup.Output);

        await using var db = new SqliteConnection($"Data Source={target};Mode=ReadOnly;Pooling=False");
        await db.OpenAsync();
        var cmd = db.CreateCommand();
        cmd.CommandText = "select count(*) from MenuItems";
        Assert.True((long)(await cmd.ExecuteScalarAsync())! > 0);
    }

    [Fact]
    public async Task Help_lists_commands()
    {
        var (code, output) = await Run("", "help");
        Assert.Equal(0, code);
        Assert.Contains("create-admin", output);
        Assert.Contains("backup", output);
    }

    [Fact]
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
        Assert.Contains("integrity_check: ok", real.Output);
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "backups"), "*.db"));

        await using var db = new SqliteConnection($"Data Source={Path.Combine(_dir, "pantrygo.db")};Mode=ReadOnly;Pooling=False");
        await db.OpenAsync();
        var cmd = db.CreateCommand();
        cmd.CommandText = "select Name from MenuCategories where Id = 4";
        Assert.Equal("Synthetic Category", await cmd.ExecuteScalarAsync());
        cmd.CommandText = "select count(*) from AspNetUsers where UserName = 'boss'";
        Assert.Equal(1L, await cmd.ExecuteScalarAsync());

        var missing = await Run("", "import-dataverse");
        Assert.NotEqual(0, missing.Code);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

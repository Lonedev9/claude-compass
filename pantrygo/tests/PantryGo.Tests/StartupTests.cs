using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;

namespace PantryGo.Tests;

/// <summary>
/// A misconfigured database must give a clear 503 and a startup-error.txt (readable through the hosting control
/// panel's file manager), never a crash (HTTP 500.30) or a secret in a log.
/// </summary>
public class StartupTests
{
    private static async Task<(HttpStatusCode Page, string Body, HttpStatusCode Health, string ErrorFile)> Start(AppFactory f, string? cs)
    {
        await using var app = f.WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:PantryGo", cs ?? ""));
        var c = app.CreateClient();
        var page = await c.GetAsync("/");
        var health = await c.GetAsync("/healthz");
        var file = Path.Combine(f.DataDir, "logs", "startup-error.txt");
        return (page.StatusCode, await page.Content.ReadAsStringAsync(), health.StatusCode, File.Exists(file) ? await File.ReadAllTextAsync(file) : "");
    }

    [Fact]
    public async Task Missing_connection_string_gives_503_and_an_explanation_file()
    {
        await using var f = new AppFactory();
        var r = await Start(f, null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.Page);
        Assert.Contains("cannot reach its database", r.Body);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.Health);
        Assert.Contains("No database connection string is configured", r.ErrorFile);
    }

    [Fact]
    public async Task Sqlite_connection_string_is_explained()
    {
        await using var f = new AppFactory();
        var r = await Start(f, "Data Source=pantrygo.db");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.Page);
        Assert.Contains("SQLite", r.ErrorFile);
    }

    [DbFact]
    public async Task Wrong_password_fails_fast_without_logging_the_password()
    {
        await using var f = new AppFactory();
        var bad = new SqlConnectionStringBuilder(f.ConnectionString) { Password = "Wr0ng-Startup-Secret" }.ConnectionString;
        var sw = Stopwatch.StartNew();
        var r = await Start(f, bad);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"startup took {sw.Elapsed}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.Page);
        Assert.Contains("18456", r.ErrorFile);
        Assert.Contains("Login failed", r.ErrorFile);
        Assert.DoesNotContain("Wr0ng-Startup-Secret", r.ErrorFile);
    }

    [DbFact]
    public async Task Healthy_site_answers_ok_and_removes_an_old_error_file()
    {
        await using var f = new AppFactory();
        Directory.CreateDirectory(Path.Combine(f.DataDir, "logs"));
        await File.WriteAllTextAsync(Path.Combine(f.DataDir, "logs", "startup-error.txt"), "old");
        var c = f.Client();
        var health = await c.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("ok", await health.Content.ReadAsStringAsync());
        Assert.False(File.Exists(Path.Combine(f.DataDir, "logs", "startup-error.txt")));
    }
}

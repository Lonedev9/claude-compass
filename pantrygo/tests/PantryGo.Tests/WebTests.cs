using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Infrastructure;
using PantryGo.Web.Services;

namespace PantryGo.Tests;

/// <summary>Runs the real app (all middleware, auth, antiforgery) against a throwaway SQLite file.</summary>
public sealed class AppFactory : WebApplicationFactory<Program>
{
    public const string AdminPassword = "Adm1nTestPassword";
    public const string StaffPassword = "St4ffTestPassword";
    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "pantrygo-tests-" + Guid.NewGuid().ToString("N"));
    /// <summary>A fresh SQL Server database; the site's startup migrations create it.</summary>
    public string ConnectionString { get; } = TestSql.Server is null ? "Server=.;Database=pgtest_unconfigured" : TestSql.NewDatabase("web");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("PantryGo:DataDirectory", DataDir);
        builder.UseSetting("ConnectionStrings:PantryGo", ConnectionString);
        builder.UseSetting("PantryGo:UseHttpsRedirection", "false");
        builder.UseSetting("PantryGo:OrderRateLimitPerMinute", "1000");
        builder.UseSetting("PantryGo:LoginRateLimitPerMinute", "1000");
    }

    private bool _seeded;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task SeedAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_seeded) return;
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await DemoData.SeedAsync(db);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await Create(users, "admin", AdminPassword, Roles.Admin);
            await Create(users, "staff", StaffPassword, Roles.Staff);
            _seeded = true;
        }
        finally { _lock.Release(); }
    }

    public static async Task Create(UserManager<ApplicationUser> users, string name, string password, string role, bool mustChange = false)
    {
        var u = new ApplicationUser { UserName = name, Email = name + "@example.test", DisplayName = name, MustChangePassword = mustChange };
        var r = await users.CreateAsync(u, password);
        if (!r.Succeeded) throw new InvalidOperationException(string.Join("; ", r.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(u, role);
    }

    public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            if (TestSql.Server is not null) TestSql.Drop(ConnectionString);
            try { Directory.Delete(DataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

public class WebTests(AppFactory factory) : IClassFixture<AppFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.SeedAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static string Token(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

    private async Task<HttpClient> SignIn(string user, string password)
    {
        var c = factory.Client();
        var page = await (await c.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var res = await c.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = user, ["Password"] = password, ["__RequestVerificationToken"] = Token(page),
        }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return c;
    }

    private async Task<(int RoomId, int PantryId, int Water)> Ids()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var room = await db.Rooms.OrderBy(r => r.Id).FirstAsync(r => !r.SeatNumberAllocated);
        var water = await db.MenuItems.SingleAsync(i => i.Name == "Still Water");
        return (room.Id, room.PantryId, water.Id);
    }

    private async Task<(HttpResponseMessage Res, JsonElement Body)> PlaceAnonymousOrder(HttpClient c, int roomId, int itemId, bool withToken = true)
    {
        var d = TestDb.D(roomId);
        // The token comes from a valid ordering page (an invalid location renders no order form).
        var page = await (await c.GetAsync("/Order/Order-Now?d=" + TestDb.D((await Ids()).RoomId))).Content.ReadAsStringAsync();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/public/orders")
        {
            Content = JsonContent.Create(new { d, lines = new[] { new { menuItemId = itemId, quantity = 1, modifierIds = Array.Empty<int>() } } }),
        };
        if (withToken) req.Headers.Add("RequestVerificationToken", Token(page));
        var res = await c.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res, text.Length > 0 && text.TrimStart().StartsWith('{') ? JsonDocument.Parse(text).RootElement : default);
    }

    // ---------------------------------------------------------------- anonymous ordering

    [DbFact]
    public async Task Anonymous_customer_can_order_and_view_confirmation()
    {
        var ids = await Ids();
        var c = factory.Client();
        var (res, body) = await PlaceAnonymousOrder(c, ids.RoomId, ids.Water);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var url = body.GetProperty("confirmationUrl").GetString()!;
        Assert.Matches("^/Order/order-confirmation/[0-9a-f]{32}$", url);

        var conf = await c.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, conf.StatusCode);
        var html = await conf.Content.ReadAsStringAsync();
        Assert.Contains("Still Water", html);
        Assert.Contains("Order #" + body.GetProperty("orderId").GetInt32(), html);
        Assert.True(conf.Headers.CacheControl?.NoStore);
    }

    [DbFact]
    public async Task Order_api_requires_antiforgery_token()
    {
        var ids = await Ids();
        var (res, _) = await PlaceAnonymousOrder(factory.Client(), ids.RoomId, ids.Water, withToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [DbFact]
    public async Task Order_api_returns_validation_errors_as_json()
    {
        var ids = await Ids();
        var (res, body) = await PlaceAnonymousOrder(factory.Client(), 987654, ids.Water);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("not valid", body.GetProperty("error").GetString());
    }

    [DbFact]
    public async Task Customer_cancel_works_through_the_confirmation_page()
    {
        var ids = await Ids();
        var c = factory.Client();
        var (_, body) = await PlaceAnonymousOrder(c, ids.RoomId, ids.Water);
        var url = body.GetProperty("confirmationUrl").GetString()!;
        var page = await (await c.GetAsync(url)).Content.ReadAsStringAsync();
        var res = await c.PostAsync(url + "/cancel", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Token(page) }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("Order Cancelled", await (await c.GetAsync(url)).Content.ReadAsStringAsync());
    }

    [DbFact]
    public async Task Legacy_sequential_confirmation_link_does_not_expose_orders()
    {
        var ids = await Ids();
        var c = factory.Client();
        var (_, body) = await PlaceAnonymousOrder(c, ids.RoomId, ids.Water);
        var html = await c.GetStringAsync("/Order/order-confirmation?OrderID=" + body.GetProperty("orderId").GetInt32());
        Assert.DoesNotContain("Still Water", html);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/Order/order-confirmation/" + new string('a', 32))).StatusCode);
    }

    [DbFact]
    public async Task Order_page_ignores_spoofed_names_and_shows_db_location()
    {
        var ids = await Ids();
        var d = QrPayload.Encode([new("RoomID", ids.RoomId.ToString()), new("Room", "<script>alert(1)</script>")]);
        var html = await factory.Client().GetStringAsync("/Order/Order-Now?d=" + d);
        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.Contains("Meeting Room 301", html);
    }

    [DbFact]
    public async Task Security_headers_are_sent()
    {
        var res = await factory.Client().GetAsync("/");
        var csp = res.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self'", csp);
        Assert.DoesNotContain("unsafe-inline", csp.Split(';').Single(p => p.Trim().StartsWith("script-src")));
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
    }

    // ---------------------------------------------------------------- authorization

    [DbTheory]
    [InlineData("/Order/operator-dashboard?PantryID=1")]
    [InlineData("/Orders")]
    [InlineData("/Admin/Buildings")]
    [InlineData("/Admin/MenuItems")]
    [InlineData("/Users")]
    [InlineData("/Reports/Consumption")]
    [InlineData("/Order/Pantry-Config")]
    public async Task Anonymous_users_are_sent_to_login(string url)
    {
        var res = await factory.Client().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("/Account/Login", res.Headers.Location!.OriginalString);
    }

    [DbFact]
    public async Task Anonymous_api_and_hub_calls_get_401()
    {
        var c = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/dashboard/orders?pantryId=1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/hubs/orders/negotiate?negotiateVersion=1", null)).StatusCode);
    }

    [DbFact]
    public async Task There_is_no_self_registration()
    {
        var c = factory.Client();
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/Account/Register")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/Identity/Account/Register")).StatusCode);
    }

    [DbTheory]
    [InlineData("/Orders", HttpStatusCode.OK)]
    [InlineData("/Order/operator-dashboard?PantryID=1", HttpStatusCode.OK)]
    [InlineData("/api/dashboard/orders?pantryId=1", HttpStatusCode.OK)]
    [InlineData("/Admin/Buildings", HttpStatusCode.Redirect)]
    [InlineData("/Admin/MenuItems/Create", HttpStatusCode.Redirect)]
    [InlineData("/Users", HttpStatusCode.Redirect)]
    [InlineData("/Reports/Consumption", HttpStatusCode.Redirect)]
    [InlineData("/Order/Pantry-Config", HttpStatusCode.Redirect)]
    public async Task Staff_can_operate_but_not_administer(string url, HttpStatusCode expected)
    {
        var c = await SignIn("staff", AppFactory.StaffPassword);
        var res = await c.GetAsync(url);
        Assert.Equal(expected, res.StatusCode);
        if (expected == HttpStatusCode.Redirect) Assert.Contains("/Account/AccessDenied", res.Headers.Location!.OriginalString);
    }

    [DbTheory]
    [InlineData("/Admin/Buildings")]
    [InlineData("/Admin/Rooms")]
    [InlineData("/Admin/Rooms/QrSheet")]
    [InlineData("/Admin/MenuItems")]
    [InlineData("/Admin/ModifierGroups")]
    [InlineData("/Admin/MenuItemModifierGroups")]
    [InlineData("/Users")]
    [InlineData("/Reports/Consumption")]
    [InlineData("/Order/Pantry-Config")]
    public async Task Admin_can_open_admin_pages(string url)
    {
        var c = await SignIn("admin", AppFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(url)).StatusCode);
    }

    [DbFact]
    public async Task Staff_can_update_order_status_via_api_with_antiforgery()
    {
        var ids = await Ids();
        var (_, body) = await PlaceAnonymousOrder(factory.Client(), ids.RoomId, ids.Water);
        var id = body.GetProperty("orderId").GetInt32();

        var c = await SignIn("staff", AppFactory.StaffPassword);
        var page = await c.GetStringAsync("/Order/operator-dashboard?PantryID=" + ids.PantryId);
        var list = await c.GetFromJsonAsync<JsonElement>("/api/dashboard/orders?pantryId=" + ids.PantryId);
        Assert.Contains(list.GetProperty("orders").EnumerateArray(), o => o.GetProperty("id").GetInt32() == id);

        HttpRequestMessage Post(object payload, bool token = true)
        {
            var m = new HttpRequestMessage(HttpMethod.Post, $"/api/dashboard/orders/{id}/status") { Content = JsonContent.Create(payload) };
            if (token) m.Headers.Add("RequestVerificationToken", Token(page));
            return m;
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Post(new { expected = 1, status = 2 }, token: false))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Post(new { expected = 1, status = 2 }))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.SendAsync(Post(new { expected = 1, status = 4 }))).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await c.SendAsync(Post(new { expected = 2, status = 1 }))).StatusCode);
    }

    [DbFact]
    public async Task Admin_form_post_saves_with_audit_and_requires_token()
    {
        var c = await SignIn("admin", AppFactory.AdminPassword);
        var page = await c.GetStringAsync("/Admin/Buildings/Create");
        var form = new Dictionary<string, string> { ["Name"] = "Annex " + Guid.NewGuid().ToString("N")[..6], ["IsActive"] = "true" };

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync("/Admin/Buildings/Create", new FormUrlEncodedContent(form))).StatusCode);
        form["__RequestVerificationToken"] = Token(page);
        Assert.Equal(HttpStatusCode.Redirect, (await c.PostAsync("/Admin/Buildings/Create", new FormUrlEncodedContent(form))).StatusCode);

        using var scope = factory.Services.CreateScope();
        var b = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Buildings.SingleAsync(x => x.Name == form["Name"]);
        Assert.Equal("admin", b.CreatedBy);
    }

    [DbFact]
    public async Task Every_post_form_on_admin_edit_pages_carries_an_antiforgery_token()
    {
        var c = await SignIn("admin", AppFactory.AdminPassword);
        foreach (var ctl in new[] { "Buildings", "Floors", "Pantries", "Rooms", "Seats", "MenuCategories", "MenuItems", "ModifierGroups", "Modifiers", "MenuItemModifierGroups" })
        {
            foreach (var url in new[] { $"/Admin/{ctl}/Create", $"/Admin/{ctl}/Edit/1" })
            {
                var html = await c.GetStringAsync(url);
                foreach (Match form in Regex.Matches(html, "<form[^>]*method=\"post\"[^>]*>(.*?)</form>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
                    Assert.True(form.Value.Contains("__RequestVerificationToken"), $"{url}: form without antiforgery token");
            }
        }
    }

    [DbFact]
    public async Task Uploaded_image_is_checked_by_content_and_served()
    {
        var c = await SignIn("admin", AppFactory.AdminPassword);
        int itemId;
        using (var scope = factory.Services.CreateScope())
            itemId = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().MenuItems.SingleAsync(i => i.Name == "Americano")).Id;
        var page = await c.GetStringAsync($"/Admin/MenuItems/Edit/{itemId}");
        var category = Regex.Match(page, "<option selected=\"selected\" value=\"(\\d+)\"").Groups[1].Value;

        async Task<HttpResponseMessage> Upload(byte[] bytes, string name)
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent("Americano"), "Name" },
                { new StringContent(category), "MenuCategoryId" },
                { new StringContent("true"), "IsActive" },
                { new StringContent(Token(page)), "__RequestVerificationToken" },
                { new ByteArrayContent(bytes), "image", name },
            };
            return await c.PostAsync($"/Admin/MenuItems/Edit/{itemId}", form);
        }

        var fake = await Upload("<html>not an image</html>"u8.ToArray(), "x.png");
        Assert.Equal(HttpStatusCode.OK, fake.StatusCode); // redisplayed with an error
        Assert.Contains("JPEG, PNG, GIF or WebP", await fake.Content.ReadAsStringAsync());

        var png = QrCodeService.Png("hello");
        Assert.Equal(HttpStatusCode.Redirect, (await Upload(png, "photo.png")).StatusCode);
        var img = await factory.Client().GetAsync($"/menu-images/{itemId}");
        Assert.Equal(HttpStatusCode.OK, img.StatusCode);
        Assert.Equal("image/png", img.Content.Headers.ContentType!.MediaType);
    }

    [DbFact]
    public async Task Room_qr_codes_are_generated_locally()
    {
        var ids = await Ids();
        var c = await SignIn("admin", AppFactory.AdminPassword);
        var page = await c.GetStringAsync($"/Admin/Rooms/Qr/{ids.RoomId}");
        Assert.DoesNotContain("qrserver.com", page);
        var link = await c.GetStringAsync($"/Admin/Rooms/OrderLink/{ids.RoomId}");
        Assert.Contains("/Order/Order-Now?d=", link);
    }

    [DbFact]
    public async Task Consumption_csv_neutralises_formula_injection()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cat = await db.MenuCategories.FirstAsync();
            db.MenuItems.Add(new MenuItem { Name = "=HYPERLINK(\"http://x\")", MenuCategoryId = cat.Id });
            await db.SaveChangesAsync();
        }
        var c = await SignIn("admin", AppFactory.AdminPassword);
        var res = await c.GetAsync("/Reports/Consumption?format=csv");
        Assert.Equal("text/csv", res.Content.Headers.ContentType!.MediaType);
        var csv = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("\n=HYPERLINK", csv.Replace("\r", ""));
        Assert.Contains("'=HYPERLINK", csv);
    }

    // ---------------------------------------------------------------- accounts

    [DbFact]
    public async Task Account_locks_after_five_failed_sign_ins()
    {
        using (var scope = factory.Services.CreateScope())
            await AppFactory.Create(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), "lockme", "L0ckMePassword1", Roles.Staff);
        var c = factory.Client();
        async Task<string> Attempt(string pw)
        {
            var page = await c.GetStringAsync("/Account/Login");
            var res = await c.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["UserName"] = "lockme", ["Password"] = pw, ["__RequestVerificationToken"] = Token(page) }));
            return res.StatusCode == HttpStatusCode.Redirect ? "signed-in" : await res.Content.ReadAsStringAsync();
        }
        for (var i = 0; i < 4; i++) Assert.Contains("Invalid user name or password", await Attempt("WrongPassword" + i));
        Assert.Contains("locked", await Attempt("WrongPassword4"));          // the 5th failure locks the account
        Assert.Contains("locked", await Attempt("L0ckMePassword1"));
    }

    [DbFact]
    public async Task New_user_must_change_temporary_password_before_using_the_app()
    {
        var admin = await SignIn("admin", AppFactory.AdminPassword);
        var page = await admin.GetStringAsync("/Users/Create");
        var name = "op" + Guid.NewGuid().ToString("N")[..6];
        var res = await admin.PostAsync("/Users/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = name, ["Email"] = name + "@example.test", ["Role"] = Roles.Staff,
            ["Password"] = "TempPassw0rdXyz", ["__RequestVerificationToken"] = Token(page),
        }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        var c = await SignIn(name, "TempPassw0rdXyz");
        var blocked = await c.GetAsync("/Orders");
        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        Assert.Contains("/Account/ChangePassword", blocked.Headers.Location!.OriginalString);

        var cp = await c.GetStringAsync("/Account/ChangePassword");
        var changed = await c.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["CurrentPassword"] = "TempPassw0rdXyz", ["NewPassword"] = "MyOwnPassw0rd12", ["ConfirmPassword"] = "MyOwnPassw0rd12",
            ["__RequestVerificationToken"] = Token(cp),
        }));
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Orders")).StatusCode);
    }

    [DbFact]
    public async Task Pantry_tablet_account_can_be_created_without_email_and_emails_stay_unique()
    {
        var admin = await SignIn("admin", AppFactory.AdminPassword);
        async Task<HttpResponseMessage> Create(string user, string email)
        {
            var page = await admin.GetStringAsync("/Users/Create");
            return await admin.PostAsync("/Users/Create", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["UserName"] = user, ["Email"] = email, ["DisplayName"] = "", ["Role"] = Roles.Staff,
                ["Password"] = "TabletPassw0rd1", ["__RequestVerificationToken"] = Token(page),
            }));
        }
        Assert.Equal(HttpStatusCode.Redirect, (await Create("pantry-3n", "")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Create("pantry-3s", "")).StatusCode);   // two accounts without email
        Assert.Equal(HttpStatusCode.Redirect, (await Create("dup1", "same@example.test")).StatusCode);
        var dup = await Create("dup2", "SAME@example.test");
        Assert.Equal(HttpStatusCode.OK, dup.StatusCode);
        Assert.Contains("already used", await dup.Content.ReadAsStringAsync());

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var tablet = await users.FindByNameAsync("pantry-3n");
        Assert.Null(tablet!.Email);
        Assert.True(await users.IsInRoleAsync(tablet, Roles.Staff));
    }

    [DbFact]
    public async Task Weak_passwords_are_rejected_when_creating_users()
    {
        var admin = await SignIn("admin", AppFactory.AdminPassword);
        var page = await admin.GetStringAsync("/Users/Create");
        var res = await admin.PostAsync("/Users/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = "weakling", ["Email"] = "weak@example.test", ["Role"] = Roles.Admin,
            ["Password"] = "password", ["__RequestVerificationToken"] = Token(page),
        }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("at least 12 characters", await res.Content.ReadAsStringAsync());
    }

    [DbFact]
    public async Task Disabled_user_cannot_sign_in()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await AppFactory.Create(users, "gone", "G0neAwayPassword", Roles.Staff);
            var u = await users.FindByNameAsync("gone");
            await users.SetLockoutEndDateAsync(u!, DateTimeOffset.MaxValue);
        }
        var c = factory.Client();
        var page = await c.GetStringAsync("/Account/Login");
        var res = await c.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["UserName"] = "gone", ["Password"] = "G0neAwayPassword", ["__RequestVerificationToken"] = Token(page) }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [DbFact]
    public async Task Last_administrator_cannot_be_demoted_or_disabled()
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var admins = await users.GetUsersInRoleAsync(Roles.Admin);
        Assert.Single(admins);
        var admin = await SignIn("admin", AppFactory.AdminPassword);
        var id = admins[0].Id;
        var page = await admin.GetStringAsync("/Users/Edit/" + id);
        var res = await admin.PostAsync("/Users/Edit/" + id, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Id"] = id, ["UserName"] = "admin", ["Email"] = "admin@example.test", ["Role"] = Roles.Staff,
            ["__RequestVerificationToken"] = Token(page),
        }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(await users.IsInRoleAsync((await users.FindByIdAsync(id))!, Roles.Admin));
    }
}

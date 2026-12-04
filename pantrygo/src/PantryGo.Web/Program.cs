using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Infrastructure;
using PantryGo.Web.Services;

var builder = WebApplication.CreateBuilder(args);
var isCli = CliCommands.IsCommand(args);
if (isCli)
{
    // Keep the console readable for maintenance commands.
    // Config rules beat SetMinimumLevel, so override the configured levels too.
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Logging:LogLevel:Default"] = "Warning",
        ["Logging:LogLevel:Microsoft"] = "Warning",
        ["Logging:LogLevel:Microsoft.EntityFrameworkCore"] = "Warning",
    });
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
}

var dataDir = builder.Configuration["PantryGo:DataDirectory"] is { Length: > 0 } configuredDir
    ? Path.GetFullPath(configuredDir, builder.Environment.ContentRootPath)
    : Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDir);

builder.Services.Configure<PantryGoOptions>(builder.Configuration.GetSection(PantryGoOptions.Section));

// ---- Data -------------------------------------------------------------------------------
var connectionString = builder.Configuration.GetConnectionString("PantryGo");
if (string.IsNullOrWhiteSpace(connectionString))
{
    connectionString = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dataDir, "pantrygo.db") }.ToString();
}
else
{
    // Relative "Data Source" paths are resolved against the data directory, not the process working directory
    // (which is the IIS worker's system folder when hosted in IIS).
    var csb = new SqliteConnectionStringBuilder(connectionString);
    if (!string.IsNullOrEmpty(csb.DataSource) && csb.DataSource != ":memory:" && !Path.IsPathRooted(csb.DataSource))
        csb.DataSource = Path.Combine(dataDir, csb.DataSource);
    connectionString = csb.ToString();
}
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserAccessor, HttpCurrentUserAccessor>();
builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connectionString));

// ---- Identity: local accounts only, no self-registration ---------------------------------
builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(o =>
    {
        o.Password.RequiredLength = 12;
        o.Password.RequireDigit = true;
        o.Password.RequireLowercase = true;
        o.Password.RequireUppercase = true;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.Lockout.AllowedForNewUsers = true;
        o.User.RequireUniqueEmail = false; // email optional; uniqueness enforced by OptionalUniqueEmailValidator
        o.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders()
    .AddUserValidator<OptionalUniqueEmailValidator>()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(5));
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "PantryGo.Auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.LoginPath = "/Account/Login";
    o.LogoutPath = "/Account/Logout";
    o.AccessDeniedPath = "/Account/AccessDenied";
    o.ExpireTimeSpan = TimeSpan.FromHours(builder.Configuration.GetValue("PantryGo:SessionHours", 12));
    o.SlidingExpiration = true;
    // API and SignalR calls get status codes instead of login-page redirects.
    o.Events.OnRedirectToLogin = ctx => RedirectOrStatus(ctx, StatusCodes.Status401Unauthorized);
    o.Events.OnRedirectToAccessDenied = ctx => RedirectOrStatus(ctx, StatusCodes.Status403Forbidden);
});

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.StaffOrAdmin, p => p.RequireAuthenticatedUser().RequireRole(Roles.Staff, Roles.Admin))
    .AddPolicy(Policies.AdminOnly, p => p.RequireAuthenticatedUser().RequireRole(Roles.Admin));

// ---- Data protection keys must survive app-pool recycles under IIS -----------------------
var dpBuilder = builder.Services.AddDataProtection()
    .SetApplicationName("PantryGo")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
if (OperatingSystem.IsWindows()) dpBuilder.ProtectKeysWithDpapi();

// ---- MVC, antiforgery, SignalR, rate limits ---------------------------------------------
builder.Services.AddControllersWithViews(o =>
    o.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "RequestVerificationToken";
    o.Cookie.Name = "PantryGo.Antiforgery";
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});
builder.Services.AddSignalR();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("orders", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("PantryGo:OrderRateLimitPerMinute", 20),
            Window = TimeSpan.FromMinutes(1),
        }));
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("PantryGo:LoginRateLimitPerMinute", 10),
            Window = TimeSpan.FromMinutes(1),
        }));
});

// ---- Reverse proxy (optional): trust X-Forwarded-For/Proto only from the listed proxy IPs ----
var knownProxies = builder.Configuration.GetSection("PantryGo:KnownProxies").Get<string[]>() ?? [];
if (knownProxies.Length > 0)
{
    builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
                           | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
        foreach (var ip in knownProxies) o.KnownProxies.Add(System.Net.IPAddress.Parse(ip));
    });
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TimeService>();
builder.Services.AddScoped<LocationService>();
builder.Services.AddScoped<BrandedQrService>();
builder.Services.AddScoped<LocationExcelService>();
builder.Services.AddSingleton(new AppPaths(dataDir));
builder.Services.AddSingleton<MaintenanceGate>();
builder.Services.AddSingleton<RestoreHooks>();
builder.Services.AddScoped<BackupService>();
builder.Services.AddScoped<MenuService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddSingleton<IOrderNotifier, SignalROrderNotifier>();

var app = builder.Build();

if (isCli)
{
    return await CliCommands.RunAsync(app, args, Console.In, Console.Out);
}

// Apply migrations and make sure the roles exist (no users are created automatically).
if (app.Configuration.GetValue("PantryGo:AutoMigrate", true))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
    var sqliteVersion = await db.Database.SqlQueryRaw<string>("select sqlite_version() as Value").SingleAsync();
    app.Logger.LogInformation("Database ready (SQLite {SqliteVersion}).", sqliteVersion);
    await RoleSeeder.EnsureRolesAsync(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>());
    if (!(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().GetUsersInRoleAsync(Roles.Admin)).Any())
    {
        app.Logger.LogWarning("No administrator account exists yet. Run 'PantryGo.Web create-admin --username <name> --email <email>' on the server.");
    }
}

if (knownProxies.Length > 0) app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/Error/{0}");
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<MaintenanceMiddleware>();
// Backup uploads for a restore may exceed the server's default 30 MB request limit; raise it for that one endpoint only.
app.Use((ctx, next) =>
{
    if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Path.Equals("/Admin/Backup/Upload", StringComparison.OrdinalIgnoreCase)
        && ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        limit.MaxRequestBodySize = ctx.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<PantryGoOptions>>().Value.MaxBackupUploadMegabytes * 1024L * 1024L + 1024 * 1024;
    return next(ctx);
});
if (app.Configuration.GetValue("PantryGo:UseHttpsRedirection", true)) app.UseHttpsRedirection();
app.MapStaticAssets();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<MustChangePasswordMiddleware>();

app.MapHub<OrdersHub>("/hubs/orders");
app.MapControllers();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}").WithStaticAssets();

app.Run();
return 0;

static Task RedirectOrStatus(Microsoft.AspNetCore.Authentication.RedirectContext<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions> ctx, int status)
{
    var path = ctx.Request.Path;
    if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") ||
        ctx.Request.Headers.Accept.ToString().Contains("application/json"))
    {
        ctx.Response.StatusCode = status;
        return Task.CompletedTask;
    }
    ctx.Response.Redirect(ctx.RedirectUri);
    return Task.CompletedTask;
}

public partial class Program;

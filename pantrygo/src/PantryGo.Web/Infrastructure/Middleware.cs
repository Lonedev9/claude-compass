using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using PantryGo.Web.Data;

namespace PantryGo.Web.Infrastructure;

public class AppClaimsPrincipalFactory(
    UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(users, roles, options)
{
    public const string MustChangePasswordClaim = "pantrygo:must_change_password";
    public const string DisplayNameClaim = "pantrygo:display_name";

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        if (user.MustChangePassword) identity.AddClaim(new Claim(MustChangePasswordClaim, "true"));
        identity.AddClaim(new Claim(DisplayNameClaim, user.DisplayName ?? user.UserName ?? ""));
        return identity;
    }
}

/// <summary>Accounts created or reset by an administrator must set their own password before doing anything else.</summary>
public class MustChangePasswordMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.User.HasClaim(AppClaimsPrincipalFactory.MustChangePasswordClaim, "true"))
        {
            var path = context.Request.Path;
            var allowed = path.StartsWithSegments("/Account/ChangePassword") || path.StartsWithSegments("/Account/Logout")
                || path.StartsWithSegments("/css") || path.StartsWithSegments("/js") || path.StartsWithSegments("/lib")
                || path.StartsWithSegments("/Error") || path.StartsWithSegments("/Order/Order-Now")
                || path.StartsWithSegments("/Order/order-confirmation") || path.StartsWithSegments("/api/public")
                || path.StartsWithSegments("/menu-images");
            if (!allowed)
            {
                if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }
                context.Response.Redirect("/Account/ChangePassword");
                return Task.CompletedTask;
            }
        }
        return next(context);
    }
}

/// <summary>Baseline security headers. All scripts and styles are served from this site (no inline code, no CDNs).</summary>
public class SecurityHeadersMiddleware(RequestDelegate next)
{
    private const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; " +
        "connect-src 'self'; font-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'";

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var h = context.Response.Headers;
            h["Content-Security-Policy"] = Csp;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "SAMEORIGIN";
            h["Referrer-Policy"] = "same-origin";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            return Task.CompletedTask;
        });
        return next(context);
    }
}

/// <summary>
/// Email is optional (shared pantry-tablet accounts have none) but, when given, must be unique.
/// Replaces Identity's RequireUniqueEmail, which would make email mandatory.
/// </summary>
public sealed class OptionalUniqueEmailValidator : IUserValidator<ApplicationUser>
{
    public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        var email = await manager.GetEmailAsync(user);
        if (string.IsNullOrWhiteSpace(email)) return IdentityResult.Success;
        var normalized = manager.NormalizeEmail(email);
        var clash = await manager.Users.AnyAsync(u => u.NormalizedEmail == normalized && u.Id != user.Id);
        return clash
            ? IdentityResult.Failed(new IdentityError { Code = "DuplicateEmail", Description = $"Email '{email}' is already used by another account." })
            : IdentityResult.Success;
    }
}

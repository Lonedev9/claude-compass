using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Controllers;

public sealed class UserRow
{
    public required ApplicationUser User { get; init; }
    public required string Role { get; init; }
    public bool IsLocked { get; init; }
}

public sealed class UserCreateViewModel
{
    [Required, StringLength(64, MinimumLength = 3), RegularExpression(@"^[A-Za-z0-9._@-]+$", ErrorMessage = "Use letters, digits and . _ @ - only.")]
    [Display(Name = "User name")] public string UserName { get; set; } = "";
    [EmailAddress, Display(Name = "Email (optional)")] public string? Email { get; set; }
    [Display(Name = "Display name"), StringLength(100)] public string? DisplayName { get; set; }
    [Required] public string Role { get; set; } = Roles.Staff;
    [Required, DataType(DataType.Password), Display(Name = "Temporary password")] public string Password { get; set; } = "";
}

public sealed class UserEditViewModel
{
    public string Id { get; set; } = "";
    public string UserName { get; set; } = "";
    [EmailAddress, Display(Name = "Email (optional)")] public string? Email { get; set; }
    [Display(Name = "Display name"), StringLength(100)] public string? DisplayName { get; set; }
    [Required] public string Role { get; set; } = Roles.Staff;
    [Display(Name = "Account disabled")] public bool Disabled { get; set; }
}

public sealed class ResetPasswordViewModel
{
    public string Id { get; set; } = "";
    public string UserName { get; set; } = "";
    [Required, DataType(DataType.Password), Display(Name = "Temporary password")] public string Password { get; set; } = "";
}

/// <summary>Administrators create Staff/Admin accounts. New and reset accounts must change their password at first sign-in.</summary>
[Authorize(Policy = Policies.AdminOnly)]
public class UsersController(UserManager<ApplicationUser> users) : Controller
{
    public async Task<IActionResult> Index()
    {
        var all = await users.Users.AsNoTracking().OrderBy(u => u.UserName).ToListAsync();
        var admins = (await users.GetUsersInRoleAsync(Roles.Admin)).Select(u => u.Id).ToHashSet();
        var staff = (await users.GetUsersInRoleAsync(Roles.Staff)).Select(u => u.Id).ToHashSet();
        return View(all.Select(u => new UserRow
        {
            User = u,
            Role = admins.Contains(u.Id) ? Roles.Admin : staff.Contains(u.Id) ? Roles.Staff : "(none)",
            IsLocked = u.LockoutEnd > DateTimeOffset.UtcNow,
        }).ToList());
    }

    [HttpGet]
    public IActionResult Create() => View(new UserCreateViewModel());

    [HttpPost]
    public async Task<IActionResult> Create(UserCreateViewModel model)
    {
        if (!Roles.All.Contains(model.Role)) ModelState.AddModelError(nameof(model.Role), "Unknown role.");
        if (!ModelState.IsValid) return View(model);
        var user = new ApplicationUser
        {
            UserName = model.UserName.Trim(),
            Email = string.IsNullOrWhiteSpace(model.Email) ? null : model.Email.Trim(),
            EmailConfirmed = !string.IsNullOrWhiteSpace(model.Email),
            DisplayName = string.IsNullOrWhiteSpace(model.DisplayName) ? model.UserName.Trim() : model.DisplayName.Trim(),
            MustChangePassword = true,
            CreatedAtUtc = DateTime.UtcNow,
            LockoutEnabled = true,
        };
        var result = await users.CreateAsync(user, model.Password);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError("", e.Description);
            model.Password = "";
            return View(model);
        }
        await users.AddToRoleAsync(user, model.Role);
        TempData["Message"] = $"User '{user.UserName}' created. They must change the temporary password at first sign-in.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        return View(new UserEditViewModel
        {
            Id = user.Id, UserName = user.UserName!, Email = user.Email, DisplayName = user.DisplayName,
            Role = await users.IsInRoleAsync(user, Roles.Admin) ? Roles.Admin : Roles.Staff,
            Disabled = user.LockoutEnd > DateTimeOffset.UtcNow.AddYears(50),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(UserEditViewModel model)
    {
        var user = await users.FindByIdAsync(model.Id);
        if (user is null) return NotFound();
        model.UserName = user.UserName!;
        if (!Roles.All.Contains(model.Role)) ModelState.AddModelError(nameof(model.Role), "Unknown role.");

        var isAdmin = await users.IsInRoleAsync(user, Roles.Admin);
        var losingAdmin = isAdmin && (model.Role != Roles.Admin || model.Disabled);
        if (losingAdmin && await ActiveAdminCountAsync() <= 1)
            ModelState.AddModelError("", "This is the only active administrator. Create another administrator first.");
        if (user.Id == users.GetUserId(User) && (model.Disabled || model.Role != Roles.Admin))
            ModelState.AddModelError("", "You cannot disable your own account or remove your own administrator role.");
        if (!ModelState.IsValid) return View(model);

        user.Email = string.IsNullOrWhiteSpace(model.Email) ? null : model.Email.Trim();
        user.NormalizedEmail = user.Email is null ? null : users.NormalizeEmail(user.Email);
        user.DisplayName = model.DisplayName?.Trim();
        user.LockoutEnd = model.Disabled ? DateTimeOffset.MaxValue : null;
        var update = await users.UpdateAsync(user);
        if (!update.Succeeded)
        {
            foreach (var e in update.Errors) ModelState.AddModelError("", e.Description);
            return View(model);
        }
        var current = await users.GetRolesAsync(user);
        if (!current.SequenceEqual([model.Role]))
        {
            await users.RemoveFromRolesAsync(user, current);
            await users.AddToRoleAsync(user, model.Role);
        }
        // Invalidate existing sessions so role or disable changes take effect promptly.
        await users.UpdateSecurityStampAsync(user);
        TempData["Message"] = $"User '{user.UserName}' updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> ResetPassword(string id)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        return View(new ResetPasswordViewModel { Id = user.Id, UserName = user.UserName! });
    }

    [HttpPost]
    public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
    {
        var user = await users.FindByIdAsync(model.Id);
        if (user is null) return NotFound();
        model.UserName = user.UserName!;
        if (!ModelState.IsValid) return View(model);
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, model.Password);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError("", e.Description);
            model.Password = "";
            return View(model);
        }
        user.MustChangePassword = true;
        user.LockoutEnd = user.LockoutEnd > DateTimeOffset.UtcNow.AddYears(50) ? user.LockoutEnd : null;
        await users.ResetAccessFailedCountAsync(user);
        await users.UpdateAsync(user);
        await users.UpdateSecurityStampAsync(user);
        TempData["Message"] = $"Password for '{user.UserName}' reset. They must change it at next sign-in.";
        return RedirectToAction(nameof(Index));
    }

    private async Task<int> ActiveAdminCountAsync() =>
        (await users.GetUsersInRoleAsync(Roles.Admin)).Count(u => !(u.LockoutEnd > DateTimeOffset.UtcNow.AddYears(50)));
}

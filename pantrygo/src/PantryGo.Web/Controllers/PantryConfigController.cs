using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Controllers;

public sealed class PantryConfigViewModel
{
    public IReadOnlyList<Pantry> Available { get; init; } = [];
    public IReadOnlyList<Pantry> Configured { get; init; } = [];
    public Pantry? JustConfigured { get; init; }
    public string? DashboardUrl { get; init; }
}

/// <summary>
/// Pantry Device Configuration: pairs a tablet with a pantry (sets IsDeviceActive) and produces the
/// dashboard URL. Admin only (the source page's access rule was inactive). Adds "Release" so a pantry
/// can be re-paired without editing the record.
/// </summary>
[Authorize(Policy = Policies.AdminOnly)]
[Route("/Order/Pantry-Config")]
public class PantryConfigController(AppDbContext db) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] int? configured, CancellationToken ct)
    {
        var active = await db.Pantries.AsNoTracking().Include(p => p.Floor)
            .Where(p => p.IsActive).OrderBy(p => p.Name).ToListAsync(ct);
        var just = configured is null ? null : active.FirstOrDefault(p => p.Id == configured && p.IsDeviceActive);
        return View(new PantryConfigViewModel
        {
            Available = active.Where(p => !p.IsDeviceActive).ToList(),
            Configured = active.Where(p => p.IsDeviceActive).ToList(),
            JustConfigured = just,
            DashboardUrl = just is null ? null : DashboardUrl(just),
        });
    }

    [HttpPost("configure")]
    public async Task<IActionResult> Configure([FromForm] int pantryId, CancellationToken ct)
    {
        var pantry = await db.Pantries.FirstOrDefaultAsync(p => p.Id == pantryId && p.IsActive, ct);
        if (pantry is null) return NotFound();
        if (pantry.IsDeviceActive)
        {
            TempData["Error"] = $"{pantry.Name} is already configured. Release it first to pair another device.";
            return RedirectToAction(nameof(Index));
        }
        pantry.IsDeviceActive = true;
        await db.SaveChangesAsync(ct);
        TempData["Message"] = "Device configured successfully! Pantry assigned to this tablet.";
        return RedirectToAction(nameof(Index), new { configured = pantry.Id });
    }

    [HttpPost("release")]
    public async Task<IActionResult> Release([FromForm] int pantryId, CancellationToken ct)
    {
        var pantry = await db.Pantries.FirstOrDefaultAsync(p => p.Id == pantryId, ct);
        if (pantry is null) return NotFound();
        pantry.IsDeviceActive = false;
        await db.SaveChangesAsync(ct);
        TempData["Message"] = $"{pantry.Name} released; it can be configured on another device.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Same parameters as the source: PantryID, PantryName, FloorID, Side.</summary>
    public string DashboardUrl(Pantry p) =>
        $"{Request.Scheme}://{Request.Host}{Request.PathBase}/Order/operator-dashboard" +
        $"?PantryID={p.Id}&PantryName={Uri.EscapeDataString(p.Name)}&FloorID={p.FloorId}" +
        $"&Side={Uri.EscapeDataString(p.Side?.Label() ?? "—")}";
}

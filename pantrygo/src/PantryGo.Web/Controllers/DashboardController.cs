using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers;

public sealed class DashboardViewModel
{
    public Pantry? Pantry { get; init; }
    public IReadOnlyList<Pantry> Pantries { get; init; } = [];
    public int RefreshSeconds { get; init; }
}

public sealed class StatusChangeRequest
{
    public OrderStatus Expected { get; set; }
    public OrderStatus Status { get; set; }
}

/// <summary>Operator Dashboard (tablet). Requires a Staff or Admin sign-in (the source page was anonymous).</summary>
[Authorize(Policy = Policies.StaffOrAdmin)]
public class DashboardController(AppDbContext db, OrderService orders, TimeService time, IOptions<PantryGoOptions> options) : Controller
{
    [HttpGet("/Order/operator-dashboard")]
    public async Task<IActionResult> Index([FromQuery(Name = "PantryID")] int? pantryId, CancellationToken ct)
    {
        Pantry? pantry = null;
        if (pantryId is not null)
            pantry = await db.Pantries.AsNoTracking().Include(p => p.Floor).FirstOrDefaultAsync(p => p.Id == pantryId, ct);
        var pantries = pantry is null
            ? await db.Pantries.AsNoTracking().Include(p => p.Floor).Where(p => p.IsActive).OrderBy(p => p.Name).ToListAsync(ct)
            : [];
        return View(new DashboardViewModel { Pantry = pantry, Pantries = pantries, RefreshSeconds = options.Value.DashboardRefreshSeconds });
    }

    [HttpGet("/api/dashboard/orders")]
    public async Task<IActionResult> Orders([FromQuery] int pantryId, CancellationToken ct)
    {
        var list = await orders.GetTodayForPantryAsync(pantryId, ct);
        return Ok(new
        {
            today = time.Today.ToString("yyyy-MM-dd"),
            orders = list.Select(o => new
            {
                id = o.Id,
                status = (int)o.Status,
                statusLabel = o.Status.Label(),
                orderTime = time.ToLocal(o.OrderDateUtc).ToString("MMM dd hh:mm tt", System.Globalization.CultureInfo.InvariantCulture),
                building = o.Building, floor = o.Floor, room = o.Room, seat = o.Seat,
                locationType = o.LocationType, pantry = o.Pantry,
                cancelledByCustomer = o.CancelledByCustomer,
                next = OrderStatusRules.AllowedNext(o.Status).Select(s => new { value = (int)s, label = s.Label() }),
                items = o.Items.Select(i => new { name = i.Name, quantity = i.Quantity, modifiers = i.Modifiers.Select(m => m.Name) }),
            }),
        });
    }

    [HttpPost("/api/dashboard/orders/{id:int}/status")]
    public async Task<IActionResult> ChangeStatus(int id, [FromBody] StatusChangeRequest request, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.Status) || !Enum.IsDefined(request.Expected))
            return BadRequest(new { error = "Unknown status." });
        var outcome = await orders.ChangeStatusAsync(id, request.Expected, request.Status, User.Identity?.Name, ct);
        return outcome switch
        {
            ChangeStatusOutcome.Changed => Ok(new { message = $"Status updated to {request.Status.Label()}" }),
            ChangeStatusOutcome.NotFound => NotFound(new { error = "Order not found." }),
            ChangeStatusOutcome.Conflict => Conflict(new { error = "This order was updated by someone else. The board has been refreshed." }),
            _ => BadRequest(new { error = $"An order cannot move from {request.Expected.Label()} to {request.Status.Label()}." }),
        };
    }
}

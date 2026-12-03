using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers;

public sealed class OrdersListViewModel
{
    public IReadOnlyList<OrderView> Orders { get; init; } = [];
    public IReadOnlyList<Pantry> Pantries { get; init; } = [];
    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public int? PantryId { get; init; }
    public OrderStatus? Status { get; init; }
    public string? Q { get; init; }
    public int Page { get; init; }
    public int TotalPages { get; init; }
    public int TotalCount { get; init; }
}

/// <summary>Read-only order list (the "Order Details" page), with the item summary built on the server.</summary>
[Authorize(Policy = Policies.StaffOrAdmin)]
public class OrdersController(AppDbContext db, OrderService orders, TimeService time) : Controller
{
    private const int PageSize = 25;

    [HttpGet("/Orders")]
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to, int? pantryId, OrderStatus? status, string? q, int page = 1, CancellationToken ct = default)
    {
        var toDate = to ?? time.Today;
        var fromDate = from ?? toDate.AddDays(-6);
        if (fromDate > toDate) (fromDate, toDate) = (toDate, fromDate);
        var (start, end) = time.UtcRange(fromDate, toDate);

        var query = db.Orders.AsNoTracking().Where(o => o.OrderDateUtc >= start && o.OrderDateUtc < end);
        if (pantryId is not null) query = query.Where(o => o.PantryId == pantryId);
        if (status is not null) query = query.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = int.TryParse(term, out var number)
                ? query.Where(o => o.Id == number)
                : query.Where(o => EF.Functions.Like(o.Room!, $"%{term}%") || EF.Functions.Like(o.Building!, $"%{term}%")
                    || EF.Functions.Like(o.Seat!, $"%{term}%") || EF.Functions.Like(o.Pantry!, $"%{term}%"));
        }

        var total = await query.CountAsync(ct);
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        page = Math.Clamp(page, 1, pages);
        var views = await orders.QueryViews(query.OrderByDescending(o => o.OrderDateUtc).Skip((page - 1) * PageSize).Take(PageSize), ct);

        return View(new OrdersListViewModel
        {
            Orders = views.OrderByDescending(o => o.OrderDateUtc).ToList(),
            Pantries = await db.Pantries.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct),
            From = fromDate, To = toDate, PantryId = pantryId, Status = status, Q = q,
            Page = page, TotalPages = pages, TotalCount = total,
        });
    }
}

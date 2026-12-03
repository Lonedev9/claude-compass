using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Services;

public sealed record ConsumptionRow(int MenuItemId, string MenuItem, int TotalQuantity, int OrderCount);

public enum ConsumptionSort { MostPopular, LeastPopular, NameAsc }

public sealed class ConsumptionQuery
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public int? PantryId { get; set; }
    public bool IncludeCancelled { get; set; }
    public ConsumptionSort Sort { get; set; } = ConsumptionSort.MostPopular;
}

/// <summary>
/// BRD "Admin/Management Consumption Report": how many times each item was ordered in a date
/// range, sortable to find the most and least popular items. "Times ordered" = sum of quantities;
/// the number of distinct orders is shown alongside. Cancelled orders are excluded unless requested.
/// Active menu items that were never ordered appear with zero, so the least-popular view is complete.
/// </summary>
public class ReportService(AppDbContext db, TimeService time)
{
    public async Task<IReadOnlyList<ConsumptionRow>> ConsumptionAsync(ConsumptionQuery q, CancellationToken ct = default)
    {
        var (start, end) = time.UtcRange(q.From, q.To);
        var items = db.OrderItems.AsNoTracking()
            .Where(i => i.Order!.OrderDateUtc >= start && i.Order.OrderDateUtc < end);
        if (!q.IncludeCancelled) items = items.Where(i => i.Order!.Status != OrderStatus.Cancelled);
        if (q.PantryId is { } pantryId) items = items.Where(i => i.Order!.PantryId == pantryId);

        var ordered = await items
            .GroupBy(i => i.MenuItemId)
            .Select(g => new
            {
                MenuItemId = g.Key,
                Name = g.Max(x => x.MenuItemName) ?? "",
                Qty = g.Sum(x => x.Quantity),
                Orders = g.Select(x => x.OrderId).Distinct().Count(),
            })
            .ToListAsync(ct);

        var rows = ordered.ToDictionary(o => o.MenuItemId, o => new ConsumptionRow(o.MenuItemId, o.Name, o.Qty, o.Orders));

        // Use the current item name where it still exists, and add never-ordered active items.
        var menuItems = await db.MenuItems.AsNoTracking().Select(m => new { m.Id, m.Name, m.IsActive }).ToListAsync(ct);
        foreach (var m in menuItems)
        {
            if (rows.TryGetValue(m.Id, out var row)) rows[m.Id] = row with { MenuItem = m.Name };
            else if (m.IsActive) rows[m.Id] = new ConsumptionRow(m.Id, m.Name, 0, 0);
        }

        var list = rows.Values;
        return (q.Sort switch
        {
            ConsumptionSort.LeastPopular => list.OrderBy(r => r.TotalQuantity).ThenBy(r => r.MenuItem, StringComparer.OrdinalIgnoreCase),
            ConsumptionSort.NameAsc => list.OrderBy(r => r.MenuItem, StringComparer.OrdinalIgnoreCase),
            _ => list.OrderByDescending(r => r.TotalQuantity).ThenBy(r => r.MenuItem, StringComparer.OrdinalIgnoreCase),
        }).ToList();
    }
}

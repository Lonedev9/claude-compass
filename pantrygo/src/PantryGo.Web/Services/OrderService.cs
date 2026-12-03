using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Services;

public sealed class PlaceOrderLine
{
    public int MenuItemId { get; set; }
    public int Quantity { get; set; }
    public List<int> ModifierIds { get; set; } = [];
}

public sealed class PlaceOrderRequest
{
    /// <summary>The raw <c>d</c> QR payload (or null when plain parameters are used).</summary>
    public string? D { get; set; }
    /// <summary>Plain query parameters (fallback when no <c>d</c>), e.g. RoomID.</summary>
    public Dictionary<string, string>? Location { get; set; }
    public string? Seat { get; set; }
    public List<PlaceOrderLine> Lines { get; set; } = [];
}

public sealed record PlaceOrderResult(bool Success, string? Error, int OrderId = 0, string? PublicToken = null, int PantryId = 0);

public sealed record OrderModifierView(string Name, int? DisplayOrder);
public sealed record OrderItemView(string Name, int Quantity, IReadOnlyList<OrderModifierView> Modifiers);
public sealed record OrderView(
    int Id, string PublicToken, DateTime OrderDateUtc, OrderStatus Status,
    string? Building, string? Floor, string? Room, string? Seat, string? Pantry, int? PantryId, string? LocationType,
    bool CancelledByCustomer, string? StatusChangedBy, IReadOnlyList<OrderItemView> Items)
{
    public string Summary => string.Join("; ", Items.Select(i =>
        i.Name + " x" + i.Quantity + (i.Modifiers.Count > 0 ? " (" + string.Join(", ", i.Modifiers.Select(m => m.Name)) + ")" : "")));
}

public enum ChangeStatusOutcome { Changed, NotFound, NotAllowed, Conflict }

public partial class OrderService(
    AppDbContext db,
    MenuService menu,
    LocationService locations,
    TimeService time,
    IOrderNotifier notifier,
    IOptions<PantryGoOptions> options,
    ILogger<OrderService> logger)
{
    [GeneratedRegex(@"^\d{1,3}$")]
    private static partial Regex SeatPattern();

    /// <summary>
    /// Validates the whole cart on the server and writes Order Master, Order Item Detail and
    /// Order Item Modifier rows in a single transaction (the source did three separate,
    /// non-transactional client-side POSTs that trusted the browser).
    /// </summary>
    public async Task<PlaceOrderResult> PlaceOrderAsync(PlaceOrderRequest request, CancellationToken ct = default)
    {
        var opts = options.Value;
        var parameters = request.D is not null
            ? QrPayload.Decode(request.D) ?? new Dictionary<string, string>()
            : new Dictionary<string, string>(request.Location ?? [], StringComparer.OrdinalIgnoreCase);
        var location = await locations.ResolveAsync(parameters, ct);
        if (location is null)
            return Fail("This ordering link is not valid or the location is no longer active. Please scan the QR code at your table again.");

        // Seat rule from Order Now v17: required (1-999, digits only) only when the room allocates seat numbers.
        string? seat = null;
        if (location.SeatRequired)
        {
            var raw = (request.Seat ?? "").Trim();
            if (raw.Length == 0) return Fail("Seat number is required.");
            if (!SeatPattern().IsMatch(raw) || int.Parse(raw) is < 1 or > 999)
                return Fail("Seat number must be between 1 and 999.");
            seat = int.Parse(raw).ToString();
        }

        if (request.Lines is not { Count: > 0 }) return Fail("Your cart is empty.");

        var menuItems = (await menu.GetMenuAsync(ct)).ToDictionary(i => i.Id);

        // Validate each line, then merge identical item+modifier combinations (the cart's merge rule).
        var merged = new List<(MenuItemDto Item, IReadOnlyList<ValidatedModifier> Mods, int Qty)>();
        foreach (var line in request.Lines)
        {
            if (!menuItems.TryGetValue(line.MenuItemId, out var item))
                return Fail("An item in your cart is no longer available. Please remove it and try again.");
            if (line.Quantity < 1 || line.Quantity > opts.MaxQuantityPerLine)
                return Fail($"Quantity for {item.Name} must be between 1 and {opts.MaxQuantityPerLine}.");
            var (mods, error) = ModifierRules.Validate(item, line.ModifierIds ?? []);
            if (error is not null) return Fail(error);

            var key = string.Join(",", mods.Select(m => m.ModifierId).Order());
            var existing = merged.FindIndex(m => m.Item.Id == item.Id &&
                string.Join(",", m.Mods.Select(x => x.ModifierId).Order()) == key);
            if (existing >= 0)
            {
                var e = merged[existing];
                var qty = e.Qty + line.Quantity;
                if (qty > opts.MaxQuantityPerLine)
                    return Fail($"Quantity for {item.Name} must be between 1 and {opts.MaxQuantityPerLine}.");
                merged[existing] = (e.Item, e.Mods, qty);
            }
            else merged.Add((item, mods, line.Quantity));
        }
        if (merged.Count > opts.MaxLinesPerOrder)
            return Fail($"An order can contain at most {opts.MaxLinesPerOrder} different items.");

        var order = new Order
        {
            PublicToken = NewToken(),
            OrderDateUtc = time.UtcNow,
            Status = OrderStatus.New,
            Building = location.Building, BuildingId = location.BuildingId,
            Floor = location.Floor, FloorId = location.FloorId,
            Pantry = location.Pantry, PantryId = location.PantryId,
            Room = location.Room, RoomId = location.RoomId,
            Seat = seat,
            LocationType = location.LocationType.Label(), LocationTypeId = (int)location.LocationType,
            Items = merged.Select(m => new OrderItem
            {
                MenuItemId = m.Item.Id,
                MenuItemName = m.Item.Name,
                Quantity = m.Qty,
                Modifiers = m.Mods.Select(x => new OrderItemModifier
                {
                    ModifierId = x.ModifierId, ModifierName = x.Name, ModifierGroupId = x.GroupId, DisplayOrder = x.DisplayOrder,
                }).ToList(),
            }).ToList(),
        };

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        logger.LogInformation("Order {OrderId} placed for pantry {PantryId} ({Lines} lines)", order.Id, order.PantryId, order.Items.Count);
        await SafeNotifyAsync(order.PantryId, order.Id, "created");
        return new PlaceOrderResult(true, null, order.Id, order.PublicToken, location.PantryId);

        static PlaceOrderResult Fail(string message) => new(false, message);
    }

    public async Task<OrderView?> GetByTokenAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 64) return null;
        return (await QueryViews(db.Orders.Where(o => o.PublicToken == token), ct)).FirstOrDefault();
    }

    /// <summary>Today's orders (business time zone) for one pantry, oldest first — the dashboard query.</summary>
    public async Task<IReadOnlyList<OrderView>> GetTodayForPantryAsync(int pantryId, CancellationToken ct = default)
    {
        var today = time.Today;
        var (start, end) = time.UtcRange(today, today);
        return await QueryViews(db.Orders
            .Where(o => o.PantryId == pantryId && o.OrderDateUtc >= start && o.OrderDateUtc < end)
            .OrderBy(o => o.OrderDateUtc), ct);
    }

    public async Task<IReadOnlyList<OrderView>> QueryViews(IQueryable<Order> query, CancellationToken ct = default)
    {
        var orders = await query.AsNoTracking()
            .Include(o => o.Items).ThenInclude(i => i.Modifiers)
            .AsSplitQuery()
            .ToListAsync(ct);
        return orders.Select(ToView).ToList();
    }

    public static OrderView ToView(Order o) => new(
        o.Id, o.PublicToken, o.OrderDateUtc, o.Status,
        o.Building, o.Floor, o.Room, o.Seat, o.Pantry, o.PantryId, o.LocationType,
        o.CancelledByCustomer, o.StatusChangedBy,
        o.Items.OrderBy(i => i.Id).Select(i => new OrderItemView(
            i.MenuItemName, i.Quantity,
            // Dashboard v6 rule: sort by group display order, unmatched last, then name.
            i.Modifiers
                .OrderBy(m => m.DisplayOrder ?? 9999)
                .ThenBy(m => m.ModifierName.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(m => new OrderModifierView(m.ModifierName, m.DisplayOrder)).ToList())).ToList());

    /// <summary>Staff status change with an optimistic check on the current status (no lost updates between tablets).</summary>
    public async Task<ChangeStatusOutcome> ChangeStatusAsync(int orderId, OrderStatus expectedCurrent, OrderStatus newStatus, string? user, CancellationToken ct = default)
    {
        var order = await db.Orders.AsNoTracking().Where(o => o.Id == orderId)
            .Select(o => new { o.Status, o.PantryId }).FirstOrDefaultAsync(ct);
        if (order is null) return ChangeStatusOutcome.NotFound;
        if (order.Status != expectedCurrent) return ChangeStatusOutcome.Conflict;
        if (!OrderStatusRules.CanStaffChange(expectedCurrent, newStatus)) return ChangeStatusOutcome.NotAllowed;

        var now = time.UtcNow;
        var rows = await db.Orders
            .Where(o => o.Id == orderId && o.Status == expectedCurrent)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, newStatus)
                .SetProperty(o => o.StatusChangedAtUtc, now)
                .SetProperty(o => o.StatusChangedBy, user)
                .SetProperty(o => o.CancelledByCustomer, false), ct);
        if (rows == 0) return ChangeStatusOutcome.Conflict;
        logger.LogInformation("Order {OrderId}: {From} -> {To} by {User}", orderId, expectedCurrent, newStatus, user);
        await SafeNotifyAsync(order.PantryId, orderId, "updated");
        return ChangeStatusOutcome.Changed;
    }

    /// <summary>Customer cancellation from the confirmation page: only while New.</summary>
    public async Task<ChangeStatusOutcome> CustomerCancelAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 64) return ChangeStatusOutcome.NotFound;
        var order = await db.Orders.AsNoTracking().Where(o => o.PublicToken == token)
            .Select(o => new { o.Id, o.Status, o.PantryId }).FirstOrDefaultAsync(ct);
        if (order is null) return ChangeStatusOutcome.NotFound;
        if (!OrderStatusRules.CanCustomerCancel(order.Status)) return ChangeStatusOutcome.NotAllowed;

        var now = time.UtcNow;
        var rows = await db.Orders
            .Where(o => o.Id == order.Id && o.Status == OrderStatus.New)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OrderStatus.Cancelled)
                .SetProperty(o => o.StatusChangedAtUtc, now)
                .SetProperty(o => o.StatusChangedBy, (string?)null)
                .SetProperty(o => o.CancelledByCustomer, true), ct);
        if (rows == 0) return ChangeStatusOutcome.NotAllowed; // staff moved it on in the meantime
        logger.LogInformation("Order {OrderId} cancelled by customer", order.Id);
        await SafeNotifyAsync(order.PantryId, order.Id, "updated");
        return ChangeStatusOutcome.Changed;
    }

    private async Task SafeNotifyAsync(int? pantryId, int orderId, string kind)
    {
        // A notification failure must never fail the order; dashboards also poll.
        try { await notifier.OrderChangedAsync(pantryId, orderId, kind); }
        catch (Exception e) { logger.LogWarning(e, "Real-time notification failed for order {OrderId}", orderId); }
    }

    private static string NewToken() =>
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}

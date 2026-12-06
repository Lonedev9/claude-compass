using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Domain;
using PantryGo.Web.Services;

namespace PantryGo.Tests;

public class OrderServiceTests
{
    private static async Task<(TestDb T, int RoomId, int SeatRoomId, int Tea, int Sugar, int NoSugar, int Low, int None, int Water)> Setup()
    {
        var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        return (t,
            (await t.RoomAsync(db, seatRequired: false)).Id,
            (await t.RoomAsync(db, seatRequired: true)).Id,
            (await t.ItemAsync(db, "Karak Tea")).Id,
            await t.ModAsync(db, "Sweetener", "Sugar"),
            await t.ModAsync(db, "Sweetener", "No Sugar"),
            await t.ModAsync(db, "Sweetener Level", "Low"),
            await t.ModAsync(db, "Sweetener Level", "None"),
            (await t.ItemAsync(db, "Still Water")).Id);
    }

    private static PlaceOrderRequest Req(int roomId, params PlaceOrderLine[] lines) =>
        new() { D = TestDb.D(roomId), Lines = [.. lines] };

    private static PlaceOrderLine Line(int item, int qty, params int[] mods) =>
        new() { MenuItemId = item, Quantity = qty, ModifierIds = [.. mods] };

    [DbFact]
    public async Task Places_an_order_with_items_modifiers_and_location_snapshot()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();

        var result = await t.Orders(db).PlaceOrderAsync(Req(s.RoomId, Line(s.Tea, 2, s.Sugar, s.Low), Line(s.Water, 1)));

        Assert.True(result.Success, result.Error);
        Assert.Matches("^[0-9a-f]{32}$", result.PublicToken);
        var order = await t.NewContext().Orders.Include(o => o.Items).ThenInclude(i => i.Modifiers).SingleAsync();
        Assert.Equal(OrderStatus.New, order.Status);
        Assert.Equal("Meeting Room 301", order.Room);
        Assert.Equal("Pantry 3N", order.Pantry);
        Assert.Equal("Meeting Room", order.LocationType);
        Assert.Null(order.Seat);
        Assert.Equal(2, order.Items.Count);
        var tea = order.Items.Single(i => i.MenuItemName == "Karak Tea");
        Assert.Equal(2, tea.Quantity);
        Assert.Equal(["Sugar", "Low"], tea.Modifiers.OrderBy(m => m.DisplayOrder).Select(m => m.ModifierName));
        Assert.Equal(t.Clock.GetUtcNow().UtcDateTime, order.OrderDateUtc);
        Assert.Contains(t.Notifier.Sent, n => n.OrderId == order.Id && n.Kind == "created" && n.PantryId == order.PantryId);
    }

    [DbFact]
    public async Task Location_names_in_the_qr_payload_are_ignored()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var req = new PlaceOrderRequest
        {
            D = QrPayload.Encode([new("RoomID", s.RoomId.ToString()), new("Room", "CEO Office"), new("PantryID", "999"), new("Pantry", "Fake")]),
            Lines = [Line(s.Water, 1)],
        };
        var result = await t.Orders(db).PlaceOrderAsync(req);
        Assert.True(result.Success, result.Error);
        var order = await t.NewContext().Orders.SingleAsync();
        Assert.Equal("Meeting Room 301", order.Room);
        Assert.Equal("Pantry 3N", order.Pantry);
    }

    [DbFact]
    public async Task Identical_lines_are_merged_and_different_modifiers_are_not()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var result = await t.Orders(db).PlaceOrderAsync(Req(s.RoomId,
            Line(s.Tea, 1, s.Sugar, s.Low), Line(s.Tea, 2, s.Low, s.Sugar), Line(s.Tea, 1, s.NoSugar, s.None)));
        Assert.True(result.Success, result.Error);
        var qty = await t.NewContext().OrderItems.OrderBy(i => i.Id).Select(i => i.Quantity).ToListAsync();
        Assert.Equal([3, 1], qty);
    }

    [DbTheory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("1000", false)]
    [InlineData("12a", false)]
    [InlineData("-5", false)]
    [InlineData("1", true)]
    [InlineData(" 007 ", true)]
    [InlineData("999", true)]
    public async Task Seat_is_validated_when_the_room_allocates_seats(string? seat, bool ok)
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var req = Req(s.SeatRoomId, Line(s.Water, 1));
        req.Seat = seat;
        var result = await t.Orders(db).PlaceOrderAsync(req);
        Assert.Equal(ok, result.Success);
        if (ok) Assert.Equal(int.Parse(seat!.Trim()).ToString(), (await t.NewContext().Orders.SingleAsync()).Seat);
    }

    [DbFact]
    public async Task Seat_is_ignored_when_the_room_does_not_allocate_seats()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var req = Req(s.RoomId, Line(s.Water, 1));
        req.Seat = "not a seat";
        Assert.True((await t.Orders(db).PlaceOrderAsync(req)).Success);
        Assert.Null((await t.NewContext().Orders.SingleAsync()).Seat);
    }

    [DbFact]
    public async Task Rejects_invalid_orders_without_writing_anything()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var svc = t.Orders(db);

        Assert.False((await svc.PlaceOrderAsync(Req(s.RoomId))).Success);                                     // empty
        Assert.False((await svc.PlaceOrderAsync(Req(99999, Line(s.Water, 1)))).Success);                      // unknown room
        Assert.False((await svc.PlaceOrderAsync(new PlaceOrderRequest { Lines = [Line(s.Water, 1)] })).Success); // no location
        Assert.False((await svc.PlaceOrderAsync(Req(s.RoomId, Line(12345, 1)))).Success);                     // unknown item
        Assert.False((await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 0)))).Success);                   // qty 0
        Assert.False((await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 21)))).Success);                  // qty > max
        Assert.False((await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 15), Line(s.Water, 10)))).Success); // merged qty > max
        Assert.False((await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Tea, 1, s.NoSugar, s.Low)))).Success);   // sweetener rule
        Assert.False((await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Tea, 1, s.Sugar)))).Success);            // required group missing
        Assert.False((await svc.PlaceOrderAsync(new PlaceOrderRequest { D = "%%%", Lines = [Line(s.Water, 1)] })).Success);

        Assert.Equal(0, await t.NewContext().Orders.CountAsync());
        Assert.Empty(t.Notifier.Sent);
    }

    [DbFact]
    public async Task Inactive_room_pantry_item_or_category_cannot_be_ordered()
    {
        var s = await Setup();
        await using var t = s.T;
        await using (var db = t.NewContext())
        {
            var room = await db.Rooms.Include(r => r.Pantry).SingleAsync(r => r.Id == s.RoomId);
            room.Pantry!.IsActive = false;
            await db.SaveChangesAsync();
            Assert.False((await t.Orders(db).PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)))).Success);
            room.Pantry.IsActive = true;
            room.IsActive = false;
            await db.SaveChangesAsync();
            Assert.False((await t.Orders(db).PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)))).Success);
            room.IsActive = true;
            var water = await db.MenuItems.Include(i => i.MenuCategory).SingleAsync(i => i.Id == s.Water);
            water.MenuCategory!.IsActive = false;
            await db.SaveChangesAsync();
        }
        await using (var db = t.NewContext())
        {
            Assert.False((await t.Orders(db).PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)))).Success);
            Assert.DoesNotContain(await new MenuService(db).GetMenuAsync(), i => i.Id == s.Water);
        }
    }

    [DbFact]
    public async Task Line_and_item_limits_are_enforced()
    {
        var s = await Setup();
        await using var t = s.T;
        t.Options.MaxLinesPerOrder = 1;
        await using var db = t.NewContext();
        var r = await t.Orders(db).PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1), Line(s.Tea, 1, s.Sugar, s.Low)));
        Assert.False(r.Success);
        Assert.Contains("at most 1", r.Error);
    }

    [DbFact]
    public async Task Staff_status_changes_follow_rules_and_detect_conflicts()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var svc = t.Orders(db);
        var id = (await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)))).OrderId;

        Assert.Equal(ChangeStatusOutcome.NotAllowed, await svc.ChangeStatusAsync(id, OrderStatus.New, OrderStatus.Completed, "staff1"));
        Assert.Equal(ChangeStatusOutcome.Changed, await svc.ChangeStatusAsync(id, OrderStatus.New, OrderStatus.InProgress, "staff1"));
        // A second operator still showing "New" gets a conflict instead of overwriting.
        Assert.Equal(ChangeStatusOutcome.Conflict, await svc.ChangeStatusAsync(id, OrderStatus.New, OrderStatus.Cancelled, "staff2"));
        Assert.Equal(ChangeStatusOutcome.Changed, await svc.ChangeStatusAsync(id, OrderStatus.InProgress, OrderStatus.Completed, "staff1"));
        Assert.Equal(ChangeStatusOutcome.NotAllowed, await svc.ChangeStatusAsync(id, OrderStatus.Completed, OrderStatus.Cancelled, "staff1"));
        Assert.Equal(ChangeStatusOutcome.NotFound, await svc.ChangeStatusAsync(424242, OrderStatus.New, OrderStatus.InProgress, "staff1"));

        var order = await t.NewContext().Orders.SingleAsync();
        Assert.Equal(OrderStatus.Completed, order.Status);
        Assert.Equal("staff1", order.StatusChangedBy);
        Assert.Equal(3, t.Notifier.Sent.Count); // created + 2 changes
    }

    [DbFact]
    public async Task Customer_can_cancel_only_while_new()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var svc = t.Orders(db);
        var a = await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)));
        var b = await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)));

        Assert.Equal(ChangeStatusOutcome.Changed, await svc.CustomerCancelAsync(a.PublicToken!));
        Assert.Equal(ChangeStatusOutcome.NotAllowed, await svc.CustomerCancelAsync(a.PublicToken!)); // already cancelled

        await svc.ChangeStatusAsync(b.OrderId, OrderStatus.New, OrderStatus.InProgress, "staff1");
        Assert.Equal(ChangeStatusOutcome.NotAllowed, await svc.CustomerCancelAsync(b.PublicToken!));
        Assert.Equal(ChangeStatusOutcome.NotFound, await svc.CustomerCancelAsync(new string('0', 32)));
        Assert.Equal(ChangeStatusOutcome.NotFound, await svc.CustomerCancelAsync(""));

        var cancelled = await t.NewContext().Orders.SingleAsync(o => o.Id == a.OrderId);
        Assert.Equal(OrderStatus.Cancelled, cancelled.Status);
        Assert.True(cancelled.CancelledByCustomer);
    }

    [DbFact]
    public async Task Today_view_returns_only_this_pantrys_orders_for_the_local_day()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var svc = t.Orders(db);
        var southRoom = await db.Rooms.Include(r => r.Pantry).SingleAsync(r => r.Pantry!.Name == "Pantry 3S");

        await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)));          // "yesterday"
        t.Clock.Advance(TimeSpan.FromDays(1));
        svc = t.Orders(db);
        var today = await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)));
        await svc.PlaceOrderAsync(Req(southRoom.Id, Line(s.Water, 1)));

        var list = await t.Orders(t.NewContext()).GetTodayForPantryAsync(today.PantryId);
        Assert.Equal([today.OrderId], list.Select(o => o.Id));
    }

    [DbFact]
    public async Task Confirmation_lookup_is_by_token_only()
    {
        var s = await Setup();
        await using var t = s.T;
        await using var db = t.NewContext();
        var svc = t.Orders(db);
        var r = await svc.PlaceOrderAsync(Req(s.RoomId, Line(s.Water, 1)));
        Assert.Equal(r.OrderId, (await svc.GetByTokenAsync(r.PublicToken!))!.Id);
        Assert.Null(await svc.GetByTokenAsync(r.OrderId.ToString()));
    }
}

public class ReportServiceTests
{
    [DbFact]
    public async Task Consumption_sums_quantities_excludes_cancelled_and_lists_unordered_items()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var svc = t.Orders(db);
        var room = (await t.RoomAsync(db, false)).Id;
        var water = (await t.ItemAsync(db, "Still Water")).Id;
        var juice = (await t.ItemAsync(db, "Orange Juice")).Id;
        var ice = await t.ModAsync(db, "Ice", "With Ice");

        PlaceOrderRequest R(params PlaceOrderLine[] l) => new() { D = TestDb.D(room), Lines = [.. l] };
        await svc.PlaceOrderAsync(R(new PlaceOrderLine { MenuItemId = water, Quantity = 3 }));
        await svc.PlaceOrderAsync(R(new PlaceOrderLine { MenuItemId = water, Quantity = 1 }, new PlaceOrderLine { MenuItemId = juice, Quantity = 2, ModifierIds = [ice] }));
        var cancelled = await svc.PlaceOrderAsync(R(new PlaceOrderLine { MenuItemId = juice, Quantity = 10, ModifierIds = [ice] }));
        await svc.CustomerCancelAsync(cancelled.PublicToken!);

        var reports = new ReportService(t.NewContext(), t.Time);
        var day = DateOnly.FromDateTime(t.Clock.GetUtcNow().UtcDateTime);
        var rows = await reports.ConsumptionAsync(new ConsumptionQuery { From = day, To = day });

        Assert.Equal("Still Water", rows[0].MenuItem);
        Assert.Equal(4, rows[0].TotalQuantity);
        Assert.Equal(2, rows[0].OrderCount);
        Assert.Equal(2, rows.Single(r => r.MenuItem == "Orange Juice").TotalQuantity);
        Assert.Equal(0, rows.Single(r => r.MenuItem == "Karak Tea").TotalQuantity);

        var withCancelled = await reports.ConsumptionAsync(new ConsumptionQuery { From = day, To = day, IncludeCancelled = true });
        Assert.Equal("Orange Juice", withCancelled[0].MenuItem);
        Assert.Equal(12, withCancelled[0].TotalQuantity);

        var least = await reports.ConsumptionAsync(new ConsumptionQuery { From = day, To = day, Sort = ConsumptionSort.LeastPopular });
        Assert.Equal(0, least[0].TotalQuantity);

        var otherDay = await reports.ConsumptionAsync(new ConsumptionQuery { From = day.AddDays(1), To = day.AddDays(1) });
        Assert.All(otherDay, r => Assert.Equal(0, r.TotalQuantity));
    }
}

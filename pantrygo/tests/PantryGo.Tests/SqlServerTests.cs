using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Services;

namespace PantryGo.Tests;

/// <summary>SQL Server specific behaviour: schema, collation, Unicode, identity, concurrency and time handling.</summary>
public class SqlServerTests
{
    [DbFact]
    public async Task Migrations_create_the_schema_and_match_the_model()
    {
        await using var t = await TestDb.CreateAsync(seed: false);
        await using var db = t.NewContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges(), "The EF model has changes without a migration.");
        // Name columns use a case-insensitive (accent-sensitive) collation regardless of the database default.
        var collation = await TestSql.ScalarAsync(t.ConnectionString,
            "SELECT collation_name FROM sys.columns WHERE object_id = OBJECT_ID('MenuItems') AND name = 'Name'");
        Assert.Equal(AppDbContext.TextCollation, collation);
        Assert.Equal("nvarchar", await TestSql.ScalarAsync(t.ConnectionString,
            "SELECT TYPE_NAME(user_type_id) FROM sys.columns WHERE object_id = OBJECT_ID('Rooms') AND name = 'Name'"));
        Assert.NotNull(await TestSql.ScalarAsync(t.ConnectionString, "SELECT OBJECT_ID('DataProtectionKeys')"));
        // Filtered unique indexes for branded QR images (one per room, one per seat, NULLs allowed).
        Assert.Equal(2, await TestSql.ScalarAsync(t.ConnectionString,
            "SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('LocationQrImages') AND is_unique = 1 AND has_filter = 1"));
        // Applying again is a no-op.
        await db.Database.MigrateAsync();
    }

    [DbFact]
    public async Task Text_comparisons_are_case_insensitive_and_unicode_is_kept()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        Assert.NotNull(await db.MenuItems.SingleOrDefaultAsync(i => i.Name == "still WATER"));
        Assert.True(await db.MenuItems.AnyAsync(i => i.Name.Contains("WATER")));
        var room = await db.Rooms.FirstAsync();
        room.Name = "غرفة الاجتماعات – Café 3";
        await db.SaveChangesAsync();
        await using var db2 = t.NewContext();
        Assert.Equal("غرفة الاجتماعات – Café 3", (await db2.Rooms.FindAsync(room.Id))!.Name);
        Assert.True(await db2.Rooms.AnyAsync(r => r.Name == "غرفة الاجتماعات – CAFÉ 3"));
    }

    [DbFact]
    public async Task Concurrent_status_changes_have_exactly_one_winner()
    {
        await using var t = await TestDb.CreateAsync();
        int orderId;
        await using (var db = t.NewContext())
        {
            var room = await t.RoomAsync(db, seatRequired: false);
            var water = await t.ItemAsync(db, "Still Water");
            var placed = await t.Orders(db).PlaceOrderAsync(new PlaceOrderRequest
                { D = TestDb.D(room.Id), Lines = [new PlaceOrderLine { MenuItemId = water.Id, Quantity = 1, ModifierIds = [] }] });
            Assert.True(placed.Success, placed.Error);
            orderId = placed.OrderId;
        }
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
        {
            await using var db = t.NewContext();
            var target = i % 2 == 0 ? OrderStatus.InProgress : OrderStatus.Cancelled;
            return await t.Orders(db).ChangeStatusAsync(orderId, OrderStatus.New, target, "tablet-" + i);
        }));
        Assert.Single(outcomes, o => o == ChangeStatusOutcome.Changed);
        Assert.All(outcomes.Where(o => o != ChangeStatusOutcome.Changed), o => Assert.Equal(ChangeStatusOutcome.Conflict, o));
    }

    [DbFact]
    public async Task Concurrent_orders_all_succeed_with_distinct_ids_and_tokens()
    {
        await using var t = await TestDb.CreateAsync();
        int roomId, waterId;
        await using (var db = t.NewContext())
        {
            roomId = (await t.RoomAsync(db, seatRequired: false)).Id;
            waterId = (await t.ItemAsync(db, "Still Water")).Id;
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var db = t.NewContext();
            return await t.Orders(db).PlaceOrderAsync(new PlaceOrderRequest
                { D = TestDb.D(roomId), Lines = [new PlaceOrderLine { MenuItemId = waterId, Quantity = 1, ModifierIds = [] }] });
        }));
        Assert.All(results, r => Assert.True(r.Success, r.Error));
        Assert.Equal(20, results.Select(r => r.OrderId).Distinct().Count());
        Assert.Equal(20, results.Select(r => r.PublicToken).Distinct().Count());
        await using var check = t.NewContext();
        Assert.Equal(20, await check.OrderItems.CountAsync());
    }

    [DbFact]
    public async Task Utc_times_round_trip_exactly()
    {
        await using var t = await TestDb.CreateAsync();
        var when = new DateTimeOffset(2026, 12, 31, 23, 59, 58, 123, TimeSpan.Zero).AddTicks(4567);
        t.Clock.SetUtcNow(when);
        int id;
        await using (var db = t.NewContext())
        {
            var room = await t.RoomAsync(db, seatRequired: false);
            var water = await t.ItemAsync(db, "Still Water");
            var r = await t.Orders(db).PlaceOrderAsync(new PlaceOrderRequest
                { D = TestDb.D(room.Id), Lines = [new PlaceOrderLine { MenuItemId = water.Id, Quantity = 1, ModifierIds = [] }] });
            id = r.OrderId;
        }
        await using var db2 = t.NewContext();
        var stored = (await db2.Orders.FindAsync(id))!.OrderDateUtc;
        Assert.Equal(when.UtcDateTime.Ticks, stored.Ticks); // datetime2(7): no rounding, no time-zone shift
    }
}

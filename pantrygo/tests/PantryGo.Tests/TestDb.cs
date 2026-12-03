using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Infrastructure;
using PantryGo.Web.Services;

namespace PantryGo.Tests;

/// <summary>Records notifications instead of sending them over SignalR.</summary>
public sealed class FakeNotifier : IOrderNotifier
{
    public List<(int? PantryId, int OrderId, string Kind)> Sent { get; } = [];
    public Task OrderChangedAsync(int? pantryId, int orderId, string kind)
    {
        Sent.Add((pantryId, orderId, kind));
        return Task.CompletedTask;
    }
}

/// <summary>
/// A private in-memory SQLite database built from the real migrations and the demo data set.
/// Uses SQLite (not the EF in-memory provider) so constraints, collation and ExecuteUpdate behave as in production.
/// </summary>
public sealed class TestDb : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    public PantryGoOptions Options { get; } = new() { TimeZone = "UTC" };
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
    public FakeNotifier Notifier { get; } = new();

    private TestDb(SqliteConnection connection) => _connection = connection;

    public static async Task<TestDb> CreateAsync(bool seed = true)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var t = new TestDb(connection);
        await using var db = t.NewContext();
        await db.Database.MigrateAsync();
        if (seed) await DemoData.SeedAsync(db);
        return t;
    }

    public AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);

    public TimeService Time => new(Microsoft.Extensions.Options.Options.Create(Options), Clock);

    public OrderService Orders(AppDbContext db)
    {
        var opts = Microsoft.Extensions.Options.Options.Create(Options);
        return new OrderService(db, new MenuService(db), new LocationService(db, opts), Time, Notifier, opts,
            NullLogger<OrderService>.Instance);
    }

    public async Task<MenuItem> ItemAsync(AppDbContext db, string name) =>
        await db.MenuItems.SingleAsync(i => i.Name == name);

    public async Task<int> ModAsync(AppDbContext db, string group, string modifier) =>
        (await db.Modifiers.Include(m => m.ModifierGroup)
            .SingleAsync(m => m.Name == modifier && m.ModifierGroup!.Name == group)).Id;

    public async Task<Room> RoomAsync(AppDbContext db, bool seatRequired) =>
        await db.Rooms.OrderBy(r => r.Id).FirstAsync(r => r.SeatNumberAllocated == seatRequired);

    public static string D(int roomId, string roomLabel = "x") =>
        QrPayload.Encode([new("RoomID", roomId.ToString()), new("Room", roomLabel)]);

    public async ValueTask DisposeAsync() => await _connection.DisposeAsync();
}

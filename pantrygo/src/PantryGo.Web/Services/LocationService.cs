using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Services;

public class PantryGoOptions
{
    public const string Section = "PantryGo";

    /// <summary>
    /// Absolute base URL encoded into QR codes, e.g. https://pantry.example.com.
    /// When empty, the URL of the current request is used.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>Time zone (Windows or IANA ID) that defines "today" on the dashboard and report dates. Empty = server local time.</summary>
    public string? TimeZone { get; set; }

    /// <summary>Dashboard polling fallback interval (the source used 30 s).</summary>
    public int DashboardRefreshSeconds { get; set; } = 30;

    /// <summary>Confirmation page auto-close countdown (the source used 30 s).</summary>
    public int ConfirmationCountdownSeconds { get; set; } = 30;

    public int MaxLinesPerOrder { get; set; } = 30;
    public int MaxQuantityPerLine { get; set; } = 20;
    public int MaxImageBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>Largest backup ZIP an administrator can upload for a restore (also raise maxAllowedContentLength in web.config).</summary>
    public int MaxBackupUploadMegabytes { get; set; } = 256;
}

/// <summary>Authoritative location for an order, resolved on the server from the scanned RoomID.</summary>
public sealed record LocationContext(
    int BuildingId, string Building,
    int FloorId, string Floor,
    int PantryId, string Pantry,
    int RoomId, string Room,
    LocationType LocationType,
    bool SeatRequired);

public class LocationService(AppDbContext db, IOptions<PantryGoOptions> options)
{
    /// <summary>
    /// Resolves the QR parameters to an active room. Only RoomID is trusted; the display names
    /// in the QR are ignored and re-read from the database, so a tampered link cannot
    /// mislabel an order or route it to another pantry.
    /// </summary>
    public async Task<LocationContext?> ResolveAsync(IReadOnlyDictionary<string, string> parameters, CancellationToken ct = default)
    {
        if (!parameters.TryGetValue("RoomID", out var raw) || !int.TryParse(raw.Trim(), out var roomId))
            return null;
        return await ResolveRoomAsync(roomId, ct);
    }

    public async Task<LocationContext?> ResolveRoomAsync(int roomId, CancellationToken ct = default)
    {
        var room = await db.Rooms.AsNoTracking()
            .Include(r => r.Pantry)
            .Include(r => r.Floor).ThenInclude(f => f!.Building)
            .FirstOrDefaultAsync(r => r.Id == roomId, ct);
        if (room is null || !room.IsActive || room.Pantry is null || !room.Pantry.IsActive
            || room.Floor is null || room.Floor.Building is null)
            return null;
        return new LocationContext(
            room.Floor.BuildingId, room.Floor.Building.Name,
            room.FloorId, room.Floor.Name,
            room.PantryId, room.Pantry.Name,
            room.Id, room.Name,
            room.LocationType,
            room.SeatNumberAllocated);
    }

    /// <summary>Builds the Order-Now URL for a room in the legacy <c>?d=</c> format (as the GenerateRoomQRCode flow did).</summary>
    public string BuildOrderUrl(Room room, string fallbackBaseUrl)
    {
        var pantry = room.Pantry ?? throw new InvalidOperationException("Room.Pantry must be loaded.");
        var floor = room.Floor ?? throw new InvalidOperationException("Room.Floor must be loaded.");
        var building = floor.Building ?? throw new InvalidOperationException("Floor.Building must be loaded.");
        var d = QrPayload.Encode(new Dictionary<string, string?>
        {
            ["BuildingID"] = building.Id.ToString(),
            ["Building"] = building.Name,
            ["FloorID"] = floor.Id.ToString(),
            ["Floor"] = floor.Name,
            ["RoomID"] = room.Id.ToString(),
            ["Room"] = room.Name,
            ["PantryID"] = pantry.Id.ToString(),
            ["Pantry"] = pantry.Name,
            ["LocationType"] = ((int)room.LocationType).ToString(),
        });
        var baseUrl = string.IsNullOrWhiteSpace(options.Value.PublicBaseUrl) ? fallbackBaseUrl : options.Value.PublicBaseUrl!;
        return baseUrl.TrimEnd('/') + "/Order/Order-Now?d=" + d;
    }
}

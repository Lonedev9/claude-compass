using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers.Admin;

[Route("Admin/Buildings/[action]/{id?}")]
public class BuildingsController(AppDbContext db) : AdminBase
{
    [HttpGet("/Admin/Buildings")]
    public async Task<IActionResult> Index(string? q, string? active, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.Buildings.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)));
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public IActionResult Create() => View("Edit", new Building());

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,IsActive")] Building model)
    {
        if (!ModelState.IsValid) return View("Edit", model);
        db.Buildings.Add(model);
        await db.SaveChangesAsync();
        Saved("Building");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id) =>
        await db.Buildings.FindAsync(id) is { } e ? View(e) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,IsActive")] Building model)
    {
        var e = await db.Buildings.FindAsync(id);
        if (e is null) return NotFound();
        if (!ModelState.IsValid) { model.Id = id; return View(model); }
        e.Name = model.Name.Trim(); e.IsActive = model.IsActive;
        await db.SaveChangesAsync();
        Saved("Building");
        return RedirectToAction(nameof(Index));
    }
}

[Route("Admin/Floors/[action]/{id?}")]
public class FloorsController(AppDbContext db) : AdminBase
{
    [HttpGet("/Admin/Floors")]
    public async Task<IActionResult> Index(string? q, string? active, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.Floors.AsNoTracking().Include(x => x.Building).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)) || EF.Functions.Like(x.Building!.Name, Like(q)));
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.Building!.Name).ThenBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public async Task<IActionResult> Create() { await Lists(); return View("Edit", new Floor()); }

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,BuildingId,IsActive")] Floor model)
    {
        await Validate(model);
        if (!ModelState.IsValid) { await Lists(); return View("Edit", model); }
        db.Floors.Add(model);
        await db.SaveChangesAsync();
        Saved("Floor");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var e = await db.Floors.FindAsync(id);
        if (e is null) return NotFound();
        await Lists();
        return View(e);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,BuildingId,IsActive")] Floor model)
    {
        var e = await db.Floors.FindAsync(id);
        if (e is null) return NotFound();
        await Validate(model);
        if (!ModelState.IsValid) { model.Id = id; await Lists(); return View(model); }
        e.Name = model.Name.Trim(); e.BuildingId = model.BuildingId; e.IsActive = model.IsActive;
        await db.SaveChangesAsync();
        Saved("Floor");
        return RedirectToAction(nameof(Index));
    }

    private async Task Validate(Floor m)
    {
        if (!await db.Buildings.AnyAsync(b => b.Id == m.BuildingId)) ModelState.AddModelError(nameof(m.BuildingId), "Choose a building.");
    }

    private async Task Lists() =>
        ViewBag.Buildings = new SelectList(await db.Buildings.AsNoTracking().OrderBy(b => b.Name).ToListAsync(), "Id", "Name");
}

[Route("Admin/Pantries/[action]/{id?}")]
public class PantriesController(AppDbContext db) : AdminBase
{
    [HttpGet("/Admin/Pantries")]
    public async Task<IActionResult> Index(string? q, string? active, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.Pantries.AsNoTracking().Include(x => x.Floor).ThenInclude(f => f!.Building).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)));
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public async Task<IActionResult> Create() { await Lists(); return View("Edit", new Pantry()); }

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,FloorId,Side,IsActive,IsDeviceActive")] Pantry model)
    {
        await Validate(model);
        if (!ModelState.IsValid) { await Lists(); return View("Edit", model); }
        db.Pantries.Add(model);
        await db.SaveChangesAsync();
        Saved("Pantry");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var e = await db.Pantries.FindAsync(id);
        if (e is null) return NotFound();
        await Lists();
        return View(e);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,FloorId,Side,IsActive,IsDeviceActive")] Pantry model)
    {
        var e = await db.Pantries.FindAsync(id);
        if (e is null) return NotFound();
        await Validate(model);
        if (!ModelState.IsValid) { model.Id = id; await Lists(); return View(model); }
        e.Name = model.Name.Trim(); e.FloorId = model.FloorId; e.Side = model.Side; e.IsActive = model.IsActive; e.IsDeviceActive = model.IsDeviceActive;
        await db.SaveChangesAsync();
        Saved("Pantry");
        return RedirectToAction(nameof(Index));
    }

    private async Task Validate(Pantry m)
    {
        if (!await db.Floors.AnyAsync(f => f.Id == m.FloorId)) ModelState.AddModelError(nameof(m.FloorId), "Choose a floor.");
        if (m.Side is not null && !Enum.IsDefined(m.Side.Value)) ModelState.AddModelError(nameof(m.Side), "Invalid side.");
    }

    private async Task Lists() =>
        ViewBag.Floors = new SelectList(
            (await db.Floors.AsNoTracking().Include(f => f.Building).OrderBy(f => f.Building!.Name).ThenBy(f => f.Name).ToListAsync())
                .Select(f => new { f.Id, Name = $"{f.Building!.Name} / {f.Name}" }), "Id", "Name");
}

[Route("Admin/Rooms/[action]/{id?}")]
public class RoomsController(AppDbContext db, LocationService locations, BrandedQrService branded) : AdminBase
{
    [HttpGet("/Admin/Rooms")]
    public async Task<IActionResult> Index(string? q, string? active, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.Rooms.AsNoTracking()
            .Include(x => x.Floor).ThenInclude(f => f!.Building).Include(x => x.Pantry).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)) || EF.Functions.Like(x.Pantry!.Name, Like(q)));
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public async Task<IActionResult> Create() { await Lists(); return View("Edit", new Room()); }

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,FloorId,PantryId,LocationType,SeatNumberAllocated,IsActive")] Room model)
    {
        await Validate(model);
        if (!ModelState.IsValid) { await Lists(); return View("Edit", model); }
        db.Rooms.Add(model);
        await db.SaveChangesAsync();
        Saved("Room");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var e = await db.Rooms.FindAsync(id);
        if (e is null) return NotFound();
        await Lists();
        return View(e);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,FloorId,PantryId,LocationType,SeatNumberAllocated,IsActive")] Room model)
    {
        var e = await db.Rooms.FindAsync(id);
        if (e is null) return NotFound();
        await Validate(model);
        if (!ModelState.IsValid) { model.Id = id; await Lists(); return View(model); }
        e.Name = model.Name.Trim(); e.FloorId = model.FloorId; e.PantryId = model.PantryId;
        e.LocationType = model.LocationType; e.SeatNumberAllocated = model.SeatNumberAllocated; e.IsActive = model.IsActive;
        await db.SaveChangesAsync();
        Saved("Room");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// QR code image for a room (replaces the GenerateRoomQRCode flow + api.qrserver.com). Returns the uploaded
    /// branded image when there is one, unless <paramref name="generated"/> asks for the system-generated code.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Qr(int id, bool generated, CancellationToken ct)
    {
        var room = await LoadRoom(id, ct);
        if (room is null) return NotFound();
        if (!generated && await branded.ImageForAsync("Rooms", id, ct) is { } img)
            return File(img.Data, img.ContentType, $"room-{room.Id}-qr-branded.{(img.ContentType == "image/png" ? "png" : "jpg")}");
        return File(QrCodeService.Png(locations.BuildOrderUrl(room, BaseUrl())), "image/png", $"room-{room.Id}-qr.png");
    }

    /// <summary>Printable QR sheet for the selected (or all active) rooms.</summary>
    [HttpGet]
    public async Task<IActionResult> QrSheet([FromQuery] int[]? ids, CancellationToken ct)
    {
        var query = db.Rooms.AsNoTracking().Include(r => r.Pantry).Include(r => r.Floor).ThenInclude(f => f!.Building).AsQueryable();
        query = ids is { Length: > 0 } ? query.Where(r => ids.Contains(r.Id)) : query.Where(r => r.IsActive);
        var rooms = await query.OrderBy(r => r.Floor!.Building!.Name).ThenBy(r => r.Floor!.Name).ThenBy(r => r.Name).ToListAsync(ct);
        var roomIds = rooms.Select(r => r.Id).ToList();
        var images = await db.LocationQrImages.AsNoTracking().Where(i => i.RoomId != null && roomIds.Contains(i.RoomId.Value))
            .Select(i => new { RoomId = i.RoomId!.Value, i.UploadedAtUtc, i.DecodedText }).ToDictionaryAsync(i => i.RoomId, ct);
        var cards = rooms.Select(r =>
        {
            var url = locations.BuildOrderUrl(r, BaseUrl());
            var img = images.GetValueOrDefault(r.Id);
            return new QrCard(r.Name, $"{r.Floor!.Building!.Name} · {r.Floor.Name} · {r.Pantry!.Name}", r.LocationType.Label(), url,
                img is null ? QrCodeService.Svg(url) : null,
                img is null ? null : $"/Admin/Rooms/QrImage/{r.Id}?v={img.UploadedAtUtc.Ticks}",
                img is not null && img.DecodedText != url, $"/Admin/Rooms/QrCode/{r.Id}");
        }).ToList();
        ViewBag.BackUrl = "/Admin/Rooms";
        return View("QrSheet", cards);
    }

    [HttpGet]
    public async Task<IActionResult> OrderLink(int id, CancellationToken ct)
    {
        var room = await LoadRoom(id, ct);
        return room is null ? NotFound() : Content(locations.BuildOrderUrl(room, BaseUrl()));
    }

    private Task<Room?> LoadRoom(int id, CancellationToken ct) =>
        db.Rooms.AsNoTracking().Include(r => r.Pantry).Include(r => r.Floor).ThenInclude(f => f!.Building)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

    private string BaseUrl() => $"{Request.Scheme}://{Request.Host}{Request.PathBase}";

    private async Task Validate(Room m)
    {
        if (!await db.Floors.AnyAsync(f => f.Id == m.FloorId)) ModelState.AddModelError(nameof(m.FloorId), "Choose a floor.");
        if (!await db.Pantries.AnyAsync(p => p.Id == m.PantryId)) ModelState.AddModelError(nameof(m.PantryId), "Choose a pantry.");
        if (!Enum.IsDefined(m.LocationType)) ModelState.AddModelError(nameof(m.LocationType), "Invalid location type.");
    }

    private async Task Lists()
    {
        ViewBag.Floors = new SelectList(
            (await db.Floors.AsNoTracking().Include(f => f.Building).OrderBy(f => f.Building!.Name).ThenBy(f => f.Name).ToListAsync())
                .Select(f => new { f.Id, Name = $"{f.Building!.Name} / {f.Name}" }), "Id", "Name");
        ViewBag.Pantries = new SelectList(await db.Pantries.AsNoTracking().OrderBy(p => p.Name).ToListAsync(), "Id", "Name");
    }
}

/// <summary>One printable QR card: either the generated SVG or the uploaded branded image.</summary>
public sealed record QrCard(string Title, string Subtitle, string Type, string Url, string? Svg, string? ImageUrl = null,
    bool ImageNotVerified = false, string? ManageUrl = null);

[Route("Admin/Seats/[action]/{id?}")]
public class SeatsController(AppDbContext db, LocationService locations, BrandedQrService branded) : AdminBase
{
    [HttpGet("/Admin/Seats")]
    public async Task<IActionResult> Index(string? q, string? active, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.Seats.AsNoTracking().Include(x => x.Room).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)) || EF.Functions.Like(x.Room!.Name, Like(q)));
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.Room!.Name).ThenBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public async Task<IActionResult> Create() { await Lists(); return View("Edit", new Seat()); }

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,RoomId,LocationType,IsActive")] Seat model)
    {
        await Validate(model);
        if (!ModelState.IsValid) { await Lists(); return View("Edit", model); }
        db.Seats.Add(model);
        await db.SaveChangesAsync();
        Saved("Seat");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var e = await db.Seats.FindAsync(id);
        if (e is null) return NotFound();
        await Lists();
        return View(e);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,RoomId,LocationType,IsActive")] Seat model)
    {
        var e = await db.Seats.FindAsync(id);
        if (e is null) return NotFound();
        await Validate(model);
        if (!ModelState.IsValid) { model.Id = id; await Lists(); return View(model); }
        e.Name = model.Name.Trim(); e.RoomId = model.RoomId; e.LocationType = model.LocationType; e.IsActive = model.IsActive;
        await db.SaveChangesAsync();
        Saved("Seat");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Seat QR codes point at the seat's room. Order Now v17 no longer reads Seat/SeatID from the
    /// URL (the customer types the seat number), so the room link is what the source would encode.
    /// Returns the seat's uploaded branded image when there is one, unless <paramref name="generated"/> is set.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Qr(int id, bool generated, CancellationToken ct)
    {
        var seat = await SeatQuery().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (seat?.Room is null) return NotFound();
        if (!generated && await branded.ImageForAsync("Seats", id, ct) is { } img)
            return File(img.Data, img.ContentType, $"seat-{seat.Id}-qr-branded.{(img.ContentType == "image/png" ? "png" : "jpg")}");
        var url = locations.BuildOrderUrl(seat.Room, BaseUrl());
        return File(QrCodeService.Png(url), "image/png", $"seat-{seat.Id}-qr.png");
    }

    /// <summary>Printable QR sheet for the selected (or all active) seats.</summary>
    [HttpGet]
    public async Task<IActionResult> QrSheet([FromQuery] int[]? ids, CancellationToken ct)
    {
        var query = SeatQuery();
        query = ids is { Length: > 0 } ? query.Where(s => ids.Contains(s.Id)) : query.Where(s => s.IsActive);
        var seats = await query.OrderBy(s => s.Room!.Name).ThenBy(s => s.Name).ToListAsync(ct);
        var seatIds = seats.Select(s => s.Id).ToList();
        var images = await db.LocationQrImages.AsNoTracking().Where(i => i.SeatId != null && seatIds.Contains(i.SeatId.Value))
            .Select(i => new { SeatId = i.SeatId!.Value, i.UploadedAtUtc, i.DecodedText }).ToDictionaryAsync(i => i.SeatId, ct);
        var cards = seats.Select(s =>
        {
            var url = locations.BuildOrderUrl(s.Room!, BaseUrl());
            var img = images.GetValueOrDefault(s.Id);
            return new QrCard($"Seat {s.Name}", $"{s.Room!.Name} · {s.Room.Floor!.Building!.Name} · {s.Room.Floor.Name}", s.LocationType.Label(), url,
                img is null ? QrCodeService.Svg(url) : null,
                img is null ? null : $"/Admin/Seats/QrImage/{s.Id}?v={img.UploadedAtUtc.Ticks}",
                img is not null && img.DecodedText != url, $"/Admin/Seats/QrCode/{s.Id}");
        }).ToList();
        ViewBag.BackUrl = "/Admin/Seats";
        return View("~/Views/Rooms/QrSheet.cshtml", cards);
    }

    private IQueryable<Seat> SeatQuery() => db.Seats.AsNoTracking()
        .Include(s => s.Room).ThenInclude(r => r!.Pantry)
        .Include(s => s.Room).ThenInclude(r => r!.Floor).ThenInclude(f => f!.Building);

    private string BaseUrl() => $"{Request.Scheme}://{Request.Host}{Request.PathBase}";

    private async Task Validate(Seat m)
    {
        if (!await db.Rooms.AnyAsync(r => r.Id == m.RoomId)) ModelState.AddModelError(nameof(m.RoomId), "Choose a room.");
        if (!Enum.IsDefined(m.LocationType)) ModelState.AddModelError(nameof(m.LocationType), "Invalid location type.");
    }

    private async Task Lists() =>
        ViewBag.Rooms = new SelectList(await db.Rooms.AsNoTracking().OrderBy(r => r.Name).ToListAsync(), "Id", "Name");
}

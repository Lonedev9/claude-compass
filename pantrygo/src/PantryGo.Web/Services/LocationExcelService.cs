using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Infrastructure;

namespace PantryGo.Web.Services;

public enum RowChangeKind { New, Changed, Unchanged }

public sealed record RowChange(int RowNumber, RowChangeKind Kind, int? Id, string Name, IReadOnlyList<string> Changes);

public sealed record RowError(int RowNumber, string Message);

/// <summary>What an uploaded workbook would do. Nothing is written until <see cref="LocationExcelService.ApplyAsync"/>.</summary>
public sealed class ImportPlan
{
    public required string Kind { get; init; }
    public List<RowChange> Rows { get; } = [];
    public List<RowError> Errors { get; } = [];
    public List<string> Warnings { get; } = [];
    public int New => Rows.Count(r => r.Kind == RowChangeKind.New);
    public int Changed => Rows.Count(r => r.Kind == RowChangeKind.Changed);
    public int Unchanged => Rows.Count(r => r.Kind == RowChangeKind.Unchanged);
    public bool CanApply => Errors.Count == 0 && New + Changed > 0;
    /// <summary>Hash of the planned changes; Apply refuses if the plan computed at apply time differs from the previewed one.</summary>
    public string Fingerprint { get; set; } = "";
    internal List<Action> Apply { get; } = [];
}

/// <summary>
/// Excel export / template / import for Rooms and Seats. IDs are kept: a row with an ID updates that record,
/// a row without an ID creates a new one, and records missing from the file are left alone (never deleted).
/// The whole import is validated first and then applied in one transaction.
/// </summary>
public class LocationExcelService(AppDbContext db, LocationService locations)
{
    public const string RoomsSheet = "Rooms";
    public const string SeatsSheet = "Seats";
    public const int MaxRows = 5000;
    public const long MaxFileBytes = 5 * 1024 * 1024;

    // Column headers (the import matches them case-insensitively; order does not matter).
    private const string HRoomId = "Room ID", HRoomName = "Room Name", HFloorId = "Floor ID", HBuilding = "Building", HFloor = "Floor",
        HPantryId = "Pantry ID", HPantry = "Pantry", HType = "Location Type", HSeatReq = "Seat Number Required", HActive = "Active",
        HLink = "Ordering Link", HSeatId = "Seat ID", HSeatName = "Seat Name", HRoom = "Room";

    private static readonly string[] YesNo = ["Yes", "No"];
    private static string[] TypeLabels => Enum.GetValues<LocationType>().Select(t => t.Label()).ToArray();

    // ------------------------------------------------------------------ export / template

    public async Task<byte[]> ExportRoomsAsync(string baseUrl, bool template, CancellationToken ct = default)
    {
        var sheet = new XlsxSheet(RoomsSheet);
        sheet.Headers.AddRange([HRoomId, HRoomName, HFloorId, HBuilding, HFloor, HPantryId, HPantry, HType, HSeatReq, HActive, HLink]);
        sheet.Widths.AddRange([10, 30, 10, 22, 16, 10, 20, 16, 22, 10, 60]);
        foreach (var c in new[] { 3, 4, 6, 10 }) sheet.InfoColumns.Add(c);
        sheet.Lists[7] = TypeLabels; sheet.Lists[8] = YesNo; sheet.Lists[9] = YesNo;
        if (!template)
        {
            var rooms = await db.Rooms.AsNoTracking().Include(r => r.Pantry).Include(r => r.Floor).ThenInclude(f => f!.Building)
                .OrderBy(r => r.Id).ToListAsync(ct);
            foreach (var r in rooms)
                sheet.Rows.Add([r.Id, r.Name, r.FloorId, r.Floor!.Building!.Name, r.Floor.Name, r.PantryId, r.Pantry!.Name,
                    r.LocationType.Label(), r.SeatNumberAllocated ? "Yes" : "No", r.IsActive ? "Yes" : "No", locations.BuildOrderUrl(r, baseUrl)]);
        }
        return XlsxWriter.Write([sheet, Instructions(rooms: true), await ListsSheetAsync(rooms: true, ct)]);
    }

    public async Task<byte[]> ExportSeatsAsync(string baseUrl, bool template, CancellationToken ct = default)
    {
        var sheet = new XlsxSheet(SeatsSheet);
        sheet.Headers.AddRange([HSeatId, HSeatName, HRoomId, HRoom, HType, HActive, HLink]);
        sheet.Widths.AddRange([10, 22, 10, 30, 16, 10, 60]);
        foreach (var c in new[] { 3, 6 }) sheet.InfoColumns.Add(c);
        sheet.Lists[4] = TypeLabels; sheet.Lists[5] = YesNo;
        if (!template)
        {
            var seats = await db.Seats.AsNoTracking()
                .Include(s => s.Room).ThenInclude(r => r!.Pantry)
                .Include(s => s.Room).ThenInclude(r => r!.Floor).ThenInclude(f => f!.Building)
                .OrderBy(s => s.Id).ToListAsync(ct);
            foreach (var s in seats)
                sheet.Rows.Add([s.Id, s.Name, s.RoomId, s.Room!.Name, s.LocationType.Label(), s.IsActive ? "Yes" : "No", locations.BuildOrderUrl(s.Room, baseUrl)]);
        }
        return XlsxWriter.Write([sheet, Instructions(rooms: false), await ListsSheetAsync(rooms: false, ct)]);
    }

    private static XlsxSheet Instructions(bool rooms)
    {
        var s = new XlsxSheet("Instructions") { IsText = true };
        s.Headers.Add(rooms ? "How to edit rooms / locations with this workbook" : "How to edit seats with this workbook");
        s.Widths.Add(130);
        var lines = new List<string>
        {
            $"Edit the '{(rooms ? RoomsSheet : SeatsSheet)}' sheet only, then upload the file on the {(rooms ? "Room-Location" : "Seat-Location")} List page (Excel → Import). You will see a preview before anything is saved.",
            "Green column headings are imported. Grey column headings are for information only and are ignored (they are refreshed on the next export).",
            rooms
                ? "Room ID: leave blank to add a new room. Keep the ID of an existing room to update it. Never copy an ID to another row: the ID is in every printed QR code."
                : "Seat ID: leave blank to add a new seat. Keep the ID of an existing seat to update it.",
            "Rows you delete from the sheet are NOT deleted in PantryGo. To retire a location, set Active to No.",
            "Blank optional cells (Active" + (rooms ? ", Seat Number Required" : "") + ") keep the current value; for new rows they default to Active = Yes" + (rooms ? " and Seat Number Required = No." : "."),
            "Location Type: Desk, Lobby, Meeting Room, Reception or Office. Yes/No columns accept Yes, No, True, False, 1 or 0.",
        };
        if (rooms)
        {
            lines.Add("Floor ID and Pantry ID: use the IDs on the 'Lists' sheet. If you leave Floor ID blank, the Building and Floor names are used (they must match exactly one floor); if you leave Pantry ID blank, the Pantry name is used.");
            lines.Add("Renaming a room, or moving it to another floor or pantry, changes the text inside newly generated QR links. Codes already printed keep working because only the Room ID is used when an order is placed, but a branded QR image made from the old link will be flagged as out of date.");
            lines.Add("Example (new room):  Room ID = (blank), Room Name = Meeting Room 4.02, Floor ID = 3, Pantry ID = 2, Location Type = Meeting Room, Seat Number Required = No, Active = Yes");
            lines.Add("Example (rename an existing room):  Room ID = 17, Room Name = Board Room (all other columns unchanged)");
        }
        else
        {
            lines.Add("Room ID: use the IDs on the 'Lists' sheet. If you leave it blank, the Room name is used (it must match exactly one room).");
            lines.Add("A seat's QR code opens its room's ordering page; the customer types the seat number.");
            lines.Add("Example (new seat):  Seat ID = (blank), Seat Name = 12, Room ID = 5, Location Type = Desk, Active = Yes");
        }
        lines.Add("Each import is all-or-nothing: if any row has an error, nothing is saved and every error is listed with its row number.");
        foreach (var l in lines) s.Rows.Add([l]);
        return s;
    }

    private async Task<XlsxSheet> ListsSheetAsync(bool rooms, CancellationToken ct)
    {
        var s = new XlsxSheet("Lists");
        if (rooms)
        {
            s.Headers.AddRange(["Floor ID", "Building", "Floor", "Floor active", "", "Pantry ID", "Pantry", "Pantry active", "", "Location Type"]);
            s.Widths.AddRange([10, 24, 18, 12, 3, 10, 22, 12, 3, 16]);
            var floors = await db.Floors.AsNoTracking().Include(f => f.Building).OrderBy(f => f.Building!.Name).ThenBy(f => f.Name).ToListAsync(ct);
            var pantries = await db.Pantries.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
            var types = TypeLabels;
            for (var i = 0; i < Math.Max(Math.Max(floors.Count, pantries.Count), types.Length); i++)
            {
                var row = new object?[10];
                if (i < floors.Count) { row[0] = floors[i].Id; row[1] = floors[i].Building!.Name; row[2] = floors[i].Name; row[3] = floors[i].IsActive ? "Yes" : "No"; }
                if (i < pantries.Count) { row[5] = pantries[i].Id; row[6] = pantries[i].Name; row[7] = pantries[i].IsActive ? "Yes" : "No"; }
                if (i < types.Length) row[9] = types[i];
                s.Rows.Add(row);
            }
        }
        else
        {
            s.Headers.AddRange(["Room ID", "Room", "Building / Floor", "Room active", "", "Location Type"]);
            s.Widths.AddRange([10, 30, 30, 12, 3, 16]);
            var roomsList = await db.Rooms.AsNoTracking().Include(r => r.Floor).ThenInclude(f => f!.Building).OrderBy(r => r.Name).ToListAsync(ct);
            var types = TypeLabels;
            for (var i = 0; i < Math.Max(roomsList.Count, types.Length); i++)
            {
                var row = new object?[6];
                if (i < roomsList.Count) { row[0] = roomsList[i].Id; row[1] = roomsList[i].Name; row[2] = $"{roomsList[i].Floor!.Building!.Name} / {roomsList[i].Floor!.Name}"; row[3] = roomsList[i].IsActive ? "Yes" : "No"; }
                if (i < types.Length) row[5] = types[i];
                s.Rows.Add(row);
            }
        }
        return s;
    }

    // ------------------------------------------------------------------ import

    /// <summary>Reads and validates a workbook against the current database. Writes nothing.</summary>
    public async Task<ImportPlan> PlanAsync(string kind, Stream workbook, CancellationToken ct = default)
    {
        var plan = new ImportPlan { Kind = kind };
        List<List<string>> rows;
        try { rows = XlsxReader.Read(workbook, kind == "Seats" ? SeatsSheet : RoomsSheet, "The workbook"); }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException or KeyNotFoundException or NullReferenceException or IOException)
        {
            plan.Errors.Add(new RowError(0, ex is InvalidDataException ? ex.Message : "The file is not a valid .xlsx workbook. Save it from Excel as 'Excel Workbook (*.xlsx)'."));
            return plan;
        }
        var headerIndex = rows.FindIndex(r => r.Any(c => !string.IsNullOrWhiteSpace(c)));
        if (headerIndex < 0) { plan.Errors.Add(new RowError(0, "The sheet is empty.")); return plan; }
        var header = rows[headerIndex].Select(h => h.Trim()).ToList();
        var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++) if (header[i].Length > 0 && !col.ContainsKey(header[i])) col[header[i]] = i;
        var data = rows.Skip(headerIndex + 1).Select((r, i) => (Number: headerIndex + 2 + i, Cells: r)).Where(r => r.Cells.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        if (data.Count > MaxRows) { plan.Errors.Add(new RowError(0, $"The sheet has {data.Count} rows; the limit is {MaxRows}.")); return plan; }

        if (kind == "Seats") await PlanSeatsAsync(plan, col, data, ct);
        else await PlanRoomsAsync(plan, col, data, ct);
        plan.Fingerprint = Fingerprint(plan);
        return plan;
    }

    private static bool RequireColumns(ImportPlan plan, Dictionary<string, int> col, params string[] names)
    {
        var missing = names.Where(n => !col.ContainsKey(n)).ToList();
        if (missing.Count > 0) plan.Errors.Add(new RowError(1, "Missing column(s): " + string.Join(", ", missing) + ". Download a fresh template or export and keep the column headings."));
        return missing.Count == 0;
    }

    private async Task PlanRoomsAsync(ImportPlan plan, Dictionary<string, int> col, List<(int Number, List<string> Cells)> data, CancellationToken ct)
    {
        if (!RequireColumns(plan, col, HRoomId, HRoomName, HType)) return;
        if (!col.ContainsKey(HFloorId) && !(col.ContainsKey(HBuilding) && col.ContainsKey(HFloor))) { plan.Errors.Add(new RowError(1, $"Missing column: {HFloorId} (or {HBuilding} and {HFloor}).")); return; }
        if (!col.ContainsKey(HPantryId) && !col.ContainsKey(HPantry)) { plan.Errors.Add(new RowError(1, $"Missing column: {HPantryId} (or {HPantry}).")); return; }

        var rooms = await db.Rooms.ToDictionaryAsync(r => r.Id, ct);
        var floors = await db.Floors.AsNoTracking().Include(f => f.Building).ToDictionaryAsync(f => f.Id, ct);
        var pantries = await db.Pantries.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var branded = (await db.LocationQrImages.AsNoTracking().Where(i => i.RoomId != null).Select(i => i.RoomId!.Value).ToListAsync(ct)).ToHashSet();
        var seenIds = new Dictionary<int, int>();
        var newKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var linkChanges = 0;

        foreach (var (n, cells) in data)
        {
            string Cell(string h) => col.TryGetValue(h, out var i) && i < cells.Count ? cells[i].Trim() : "";
            var errors = new List<string>();
            var name = Cell(HRoomName);
            int? id = ParseId(Cell(HRoomId), HRoomId, errors);
            Room? existing = null;
            if (id is int x)
            {
                if (seenIds.TryGetValue(x, out var first)) errors.Add($"Room ID {x} appears more than once (also on row {first}).");
                else seenIds[x] = n;
                if (!rooms.TryGetValue(x, out existing)) errors.Add($"Room ID {x} does not exist. Leave Room ID blank to add a new room.");
            }
            if (name.Length == 0) errors.Add("Room Name is required.");
            else if (name.Length > 850) errors.Add("Room Name is longer than 850 characters.");

            // Floor: ID wins; otherwise Building + Floor names.
            int? floorId = ParseId(Cell(HFloorId), HFloorId, errors);
            if (floorId is int f && !floors.ContainsKey(f)) { errors.Add($"Floor ID {f} does not exist (see the Lists sheet)."); floorId = null; }
            else if (floorId is null && Cell(HFloorId).Length == 0)
            {
                var (b, fl) = (Cell(HBuilding), Cell(HFloor));
                if (b.Length > 0 && fl.Length > 0)
                {
                    var matches = floors.Values.Where(v => v.Name.Equals(fl, StringComparison.OrdinalIgnoreCase) && v.Building!.Name.Equals(b, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matches.Count == 1) floorId = matches[0].Id;
                    else errors.Add(matches.Count == 0 ? $"No floor '{fl}' in building '{b}'." : $"Several floors are called '{fl}' in '{b}'; use Floor ID.");
                }
                else if (existing is not null) floorId = existing.FloorId;
                else errors.Add("Floor ID is required (or Building and Floor).");
            }
            if (floorId is int fid && Cell(HFloorId).Length > 0 && Cell(HFloor).Length > 0 && floors.TryGetValue(fid, out var fo) && !fo.Name.Equals(Cell(HFloor), StringComparison.OrdinalIgnoreCase))
                plan.Warnings.Add($"Row {n}: Floor column says '{Cell(HFloor)}' but Floor ID {fid} is '{fo.Name}'. The Floor ID is used.");

            int? pantryId = ParseId(Cell(HPantryId), HPantryId, errors);
            if (pantryId is int p && !pantries.ContainsKey(p)) { errors.Add($"Pantry ID {p} does not exist (see the Lists sheet)."); pantryId = null; }
            else if (pantryId is null && Cell(HPantryId).Length == 0)
            {
                var pn = Cell(HPantry);
                if (pn.Length > 0)
                {
                    var matches = pantries.Values.Where(v => v.Name.Equals(pn, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matches.Count == 1) pantryId = matches[0].Id;
                    else errors.Add(matches.Count == 0 ? $"No pantry called '{pn}'." : $"Several pantries are called '{pn}'; use Pantry ID.");
                }
                else if (existing is not null) pantryId = existing.PantryId;
                else errors.Add("Pantry ID is required (or Pantry).");
            }
            if (pantryId is int pid && Cell(HPantryId).Length > 0 && Cell(HPantry).Length > 0 && pantries.TryGetValue(pid, out var po) && !po.Name.Equals(Cell(HPantry), StringComparison.OrdinalIgnoreCase))
                plan.Warnings.Add($"Row {n}: Pantry column says '{Cell(HPantry)}' but Pantry ID {pid} is '{po.Name}'. The Pantry ID is used.");

            var type = ParseType(Cell(HType), errors, required: existing is null) ?? existing?.LocationType;
            var seatReq = ParseYesNo(Cell(HSeatReq), HSeatReq, errors) ?? existing?.SeatNumberAllocated ?? false;
            var active = ParseYesNo(Cell(HActive), HActive, errors) ?? existing?.IsActive ?? true;

            if (errors.Count > 0) { plan.Errors.AddRange(errors.Select(e => new RowError(n, e))); continue; }

            if (pantries[pantryId!.Value] is { IsActive: false } ip && active) plan.Warnings.Add($"Row {n}: pantry '{ip.Name}' is inactive, so customers cannot order from this room.");
            if (existing is null)
            {
                var key = $"{floorId}|{name}";
                if (!newKeys.Add(key)) plan.Warnings.Add($"Row {n}: another new row has the same name on the same floor.");
                if (rooms.Values.Any(r => r.FloorId == floorId && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    plan.Warnings.Add($"Row {n}: a room called '{name}' already exists on that floor. If you meant to update it, put its Room ID in the row; otherwise a second room is created.");
                var room = new Room { Name = name, FloorId = floorId!.Value, PantryId = pantryId!.Value, LocationType = type!.Value, SeatNumberAllocated = seatReq, IsActive = active };
                plan.Rows.Add(new RowChange(n, RowChangeKind.New, null, name,
                    [$"Floor {Describe(floors[floorId!.Value])}", $"Pantry {pantries[pantryId!.Value].Name}", type.Value.Label(), seatReq ? "Seat required" : "No seat", active ? "Active" : "Inactive"]));
                plan.Apply.Add(() => db.Rooms.Add(room));
            }
            else
            {
                var changes = new List<string>();
                if (existing.Name != name) changes.Add($"Name: {existing.Name} → {name}");
                if (existing.FloorId != floorId) changes.Add($"Floor: {Describe(floors[existing.FloorId])} → {Describe(floors[floorId!.Value])}");
                if (existing.PantryId != pantryId) changes.Add($"Pantry: {pantries[existing.PantryId].Name} → {pantries[pantryId!.Value].Name}");
                if (existing.LocationType != type) changes.Add($"Location type: {existing.LocationType.Label()} → {type!.Value.Label()}");
                if (existing.SeatNumberAllocated != seatReq) changes.Add($"Seat number required: {YN(existing.SeatNumberAllocated)} → {YN(seatReq)}");
                if (existing.IsActive != active) changes.Add($"Active: {YN(existing.IsActive)} → {YN(active)}");
                var linkChanges1 = existing.Name != name || existing.FloorId != floorId || existing.PantryId != pantryId || existing.LocationType != type;
                if (linkChanges1 && branded.Contains(existing.Id)) linkChanges++;
                plan.Rows.Add(new RowChange(n, changes.Count == 0 ? RowChangeKind.Unchanged : RowChangeKind.Changed, existing.Id, name, changes));
                if (changes.Count > 0)
                {
                    var (e, nm, fl, pa, ty, sr, ac) = (existing, name, floorId!.Value, pantryId!.Value, type!.Value, seatReq, active);
                    plan.Apply.Add(() => { e.Name = nm; e.FloorId = fl; e.PantryId = pa; e.LocationType = ty; e.SeatNumberAllocated = sr; e.IsActive = ac; });
                }
            }
        }
        if (linkChanges > 0)
            plan.Warnings.Add($"{linkChanges} room(s) with a branded QR image will get a different ordering link (name, floor, pantry or type changes). Printed codes keep working, but those branded images will be flagged as out of date.");
    }

    private async Task PlanSeatsAsync(ImportPlan plan, Dictionary<string, int> col, List<(int Number, List<string> Cells)> data, CancellationToken ct)
    {
        if (!RequireColumns(plan, col, HSeatId, HSeatName, HType)) return;
        if (!col.ContainsKey(HRoomId) && !col.ContainsKey(HRoom)) { plan.Errors.Add(new RowError(1, $"Missing column: {HRoomId} (or {HRoom}).")); return; }

        var seats = await db.Seats.ToDictionaryAsync(s => s.Id, ct);
        var rooms = await db.Rooms.AsNoTracking().ToDictionaryAsync(r => r.Id, ct);
        var seenIds = new Dictionary<int, int>();
        var newKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (n, cells) in data)
        {
            string Cell(string h) => col.TryGetValue(h, out var i) && i < cells.Count ? cells[i].Trim() : "";
            var errors = new List<string>();
            var name = Cell(HSeatName);
            int? id = ParseId(Cell(HSeatId), HSeatId, errors);
            Seat? existing = null;
            if (id is int x)
            {
                if (seenIds.TryGetValue(x, out var first)) errors.Add($"Seat ID {x} appears more than once (also on row {first}).");
                else seenIds[x] = n;
                if (!seats.TryGetValue(x, out existing)) errors.Add($"Seat ID {x} does not exist. Leave Seat ID blank to add a new seat.");
            }
            if (name.Length == 0) errors.Add("Seat Name is required.");
            else if (name.Length > 850) errors.Add("Seat Name is longer than 850 characters.");

            int? roomId = ParseId(Cell(HRoomId), HRoomId, errors);
            if (roomId is int r && !rooms.ContainsKey(r)) { errors.Add($"Room ID {r} does not exist (see the Lists sheet)."); roomId = null; }
            else if (roomId is null && Cell(HRoomId).Length == 0)
            {
                var rn = Cell(HRoom);
                if (rn.Length > 0)
                {
                    var matches = rooms.Values.Where(v => v.Name.Equals(rn, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matches.Count == 1) roomId = matches[0].Id;
                    else errors.Add(matches.Count == 0 ? $"No room called '{rn}'." : $"Several rooms are called '{rn}'; use Room ID.");
                }
                else if (existing is not null) roomId = existing.RoomId;
                else errors.Add("Room ID is required (or Room).");
            }
            if (roomId is int rid && Cell(HRoomId).Length > 0 && Cell(HRoom).Length > 0 && rooms.TryGetValue(rid, out var ro) && !ro.Name.Equals(Cell(HRoom), StringComparison.OrdinalIgnoreCase))
                plan.Warnings.Add($"Row {n}: Room column says '{Cell(HRoom)}' but Room ID {rid} is '{ro.Name}'. The Room ID is used.");

            var type = ParseType(Cell(HType), errors, required: existing is null) ?? existing?.LocationType;
            var active = ParseYesNo(Cell(HActive), HActive, errors) ?? existing?.IsActive ?? true;
            if (errors.Count > 0) { plan.Errors.AddRange(errors.Select(e => new RowError(n, e))); continue; }

            if (existing is null)
            {
                if (!newKeys.Add($"{roomId}|{name}")) plan.Warnings.Add($"Row {n}: another new row has the same seat name in the same room.");
                if (seats.Values.Any(s => s.RoomId == roomId && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    plan.Warnings.Add($"Row {n}: seat '{name}' already exists in that room. If you meant to update it, put its Seat ID in the row; otherwise a second seat is created.");
                var seat = new Seat { Name = name, RoomId = roomId!.Value, LocationType = type!.Value, IsActive = active };
                plan.Rows.Add(new RowChange(n, RowChangeKind.New, null, name, [$"Room {rooms[roomId.Value].Name}", type.Value.Label(), active ? "Active" : "Inactive"]));
                plan.Apply.Add(() => db.Seats.Add(seat));
            }
            else
            {
                var changes = new List<string>();
                if (existing.Name != name) changes.Add($"Name: {existing.Name} → {name}");
                if (existing.RoomId != roomId) changes.Add($"Room: {rooms[existing.RoomId].Name} → {rooms[roomId!.Value].Name}");
                if (existing.LocationType != type) changes.Add($"Location type: {existing.LocationType.Label()} → {type!.Value.Label()}");
                if (existing.IsActive != active) changes.Add($"Active: {YN(existing.IsActive)} → {YN(active)}");
                plan.Rows.Add(new RowChange(n, changes.Count == 0 ? RowChangeKind.Unchanged : RowChangeKind.Changed, existing.Id, name, changes));
                if (changes.Count > 0)
                {
                    var (e, nm, ro2, ty, ac) = (existing, name, roomId!.Value, type!.Value, active);
                    plan.Apply.Add(() => { e.Name = nm; e.RoomId = ro2; e.LocationType = ty; e.IsActive = ac; });
                }
            }
        }
    }

    /// <summary>
    /// Re-plans the workbook against the current database and applies it in one transaction, but only if the plan
    /// still matches the previewed fingerprint (so nothing changes that the administrator did not see).
    /// </summary>
    public async Task<(ImportPlan Plan, bool Applied, string? Problem)> ApplyAsync(string kind, Stream workbook, string expectedFingerprint, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var plan = await PlanAsync(kind, workbook, ct);
        if (!plan.CanApply) return (plan, false, plan.Errors.Count > 0 ? "The workbook has errors; nothing was saved." : "There is nothing to change.");
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(plan.Fingerprint), Encoding.ASCII.GetBytes(expectedFingerprint ?? "")))
            return (plan, false, "The data changed since the preview was made (someone else edited rooms or seats). Review the updated preview and apply again.");
        foreach (var a in plan.Apply) a();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (plan, true, null);
    }

    // ------------------------------------------------------------------ helpers

    private static string Describe(Floor f) => $"{f.Building?.Name} / {f.Name}";
    private static string YN(bool b) => b ? "Yes" : "No";

    private static int? ParseId(string s, string column, List<string> errors)
    {
        if (s.Length == 0) return null;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == Math.Floor(d) && d is > 0 and < int.MaxValue) return (int)d;
        errors.Add($"{column} '{s}' is not a valid ID (a whole number).");
        return null;
    }

    private static bool? ParseYesNo(string s, string column, List<string> errors)
    {
        if (s.Length == 0) return null;
        switch (s.ToLowerInvariant())
        {
            case "yes" or "y" or "true" or "1": return true;
            case "no" or "n" or "false" or "0": return false;
            default: errors.Add($"{column} '{s}' must be Yes or No."); return null;
        }
    }

    private static LocationType? ParseType(string s, List<string> errors, bool required)
    {
        if (s.Length == 0)
        {
            if (required) errors.Add("Location Type is required (Desk, Lobby, Meeting Room, Reception or Office).");
            return null;
        }
        foreach (var t in Enum.GetValues<LocationType>())
            if (t.Label().Equals(s, StringComparison.OrdinalIgnoreCase) || t.ToString().Equals(s.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) || ((int)t).ToString() == s)
                return t;
        errors.Add($"Location Type '{s}' is not valid. Use Desk, Lobby, Meeting Room, Reception or Office.");
        return null;
    }

    private static string Fingerprint(ImportPlan plan)
    {
        var sb = new StringBuilder(plan.Kind);
        foreach (var r in plan.Rows) sb.Append('\n').Append(r.RowNumber).Append('|').Append(r.Kind).Append('|').Append(r.Id).Append('|').Append(r.Name).Append('|').AppendJoin(';', r.Changes);
        foreach (var e in plan.Errors) sb.Append("\nE").Append(e.RowNumber).Append(e.Message);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}

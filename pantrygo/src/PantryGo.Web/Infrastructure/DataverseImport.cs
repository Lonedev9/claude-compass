using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Controllers.Admin;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Infrastructure;

/// <summary>
/// One Dataverse value. CMT exports give lookups as GUID + display name; CSV/Excel exports give the
/// lookup's display name only (in <see cref="Value"/>).
/// </summary>
public sealed record DvField(string? Value, Guid? LookupId = null, string? LookupName = null);

public sealed class DvRecord
{
    public Guid? Id { get; set; }
    public Dictionary<string, DvField> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>First non-empty field among the given logical names / display labels.</summary>
    public DvField? Get(params string[] keys)
    {
        foreach (var k in keys)
            if (Fields.TryGetValue(k, out var f) && (!string.IsNullOrWhiteSpace(f.Value) || f.LookupId is not null)) return f;
        return null;
    }

    public string? Text(params string[] keys) => Get(keys)?.Value?.Trim();
}

/// <summary>Records grouped by Dataverse logical entity name (lower case, e.g. "cr844_building").</summary>
public sealed class DvDataset
{
    public Dictionary<string, List<DvRecord>> Entities { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> SourceNotes { get; } = [];
    public List<DvRecord> Of(string entity) => Entities.TryGetValue(entity, out var l) ? l : [];
    public void Add(string entity, DvRecord r)
    {
        if (!Entities.TryGetValue(entity, out var l)) Entities[entity] = l = [];
        l.Add(r);
    }
}

/// <summary>
/// Reads a Dataverse export of the PantryGo tables:
/// <list type="bullet">
/// <item>Configuration Migration Tool output: <c>data.zip</c>, or the <c>data.xml</c> inside it (preferred: carries GUIDs and note attachments).</item>
/// <item>A folder of per-table <c>.csv</c> or <c>.xlsx</c> files (Dataverse "Export data" / "Export to Excel"), named after the table.</item>
/// </list>
/// </summary>
public static class DataverseReader
{
    /// <summary>Tables this importer understands, with the words used to recognise CSV/Excel file names.</summary>
    public static readonly (string Entity, string[] Names)[] Tables =
    [
        ("cr844_menuitemmodifiergroup", ["cr844_menuitemmodifiergroup", "menuitemmodifiergroup", "menuitemmodifiergroups", "menuitem_modifiergroup"]),
        ("cr844_orderitemmodifier", ["cr844_orderitemmodifier", "orderitemmodifier", "orderitemmodifiers"]),
        ("cr844_orderitemdetail", ["cr844_orderitemdetail", "orderitemdetail", "orderitemdetails"]),
        ("cr844_ordermaster", ["cr844_ordermaster", "ordermaster", "ordermasters"]),
        ("cr844_modifiergroup", ["cr844_modifiergroup", "modifiergroup", "modifiergroups"]),
        ("cr844_menucategory", ["cr844_menucategory", "menucategory", "menucategories"]),
        ("cr844_menuitem", ["cr844_menuitem", "menuitem", "menuitems"]),
        ("cr844_modifier", ["cr844_modifier", "modifier", "modifiers"]),
        ("cr844_building", ["cr844_building", "building", "buildings"]),
        ("cr844_floor", ["cr844_floor", "floor", "floors"]),
        ("cr844_pantry", ["cr844_pantry", "pantry", "pantries"]),
        ("cr844_room", ["cr844_room", "room", "rooms"]),
        ("cr844_seat", ["cr844_seat", "seat", "seats"]),
        ("annotation", ["annotation", "annotations", "note", "notes"]),
    ];

    public static DvDataset Load(string path)
    {
        var ds = new DvDataset();
        path = Path.GetFullPath(path);
        if (Directory.Exists(path))
        {
            var xml = Directory.GetFiles(path, "data.xml", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (xml is not null) ReadCmtXml(XDocument.Load(xml), ds, xml);
            foreach (var zip in Directory.GetFiles(path, "*.zip")) ReadCmtZip(zip, ds);
            foreach (var f in Directory.GetFiles(path).Where(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)).Order())
                ReadTableFile(f, ds);
        }
        else if (File.Exists(path))
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".zip") ReadCmtZip(path, ds);
            else if (ext == ".xml") ReadCmtXml(XDocument.Load(path), ds, path);
            else if (ext is ".csv" or ".xlsx") ReadTableFile(path, ds);
            else throw new InvalidDataException($"Unsupported file type '{ext}'. Use a CMT data.zip/data.xml, or .csv/.xlsx files.");
        }
        else throw new FileNotFoundException($"Not found: {path}");
        return ds;
    }

    private static void ReadCmtZip(string zipPath, DvDataset ds)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.Equals("data.xml", StringComparison.OrdinalIgnoreCase))
                    ?? zip.Entries.FirstOrDefault(e => e.Name.Equals("data.xml", StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            ds.SourceNotes.Add($"{Path.GetFileName(zipPath)}: no data.xml inside, skipped (is it a solution export? Solutions contain no rows).");
            return;
        }
        using var s = entry.Open();
        ReadCmtXml(XDocument.Load(s), ds, $"{Path.GetFileName(zipPath)}!{entry.FullName}");
    }

    /// <summary>CMT format: &lt;entities&gt;&lt;entity name=".."&gt;&lt;records&gt;&lt;record id=".."&gt;&lt;field name=".." value=".." [lookupentity lookupentityname]/&gt;</summary>
    public static void ReadCmtXml(XDocument doc, DvDataset ds, string source)
    {
        var n = 0;
        foreach (var entity in doc.Descendants().Where(e => e.Name.LocalName == "entity"))
        {
            var name = (string?)entity.Attribute("name");
            if (string.IsNullOrEmpty(name)) continue;
            foreach (var rec in entity.Descendants().Where(e => e.Name.LocalName == "record"))
            {
                var r = new DvRecord { Id = Guid.TryParse((string?)rec.Attribute("id"), out var g) ? g : null };
                foreach (var f in rec.Elements().Where(e => e.Name.LocalName == "field"))
                {
                    var fname = (string?)f.Attribute("name");
                    if (fname is null) continue;
                    var value = (string?)f.Attribute("value") ?? f.Value;
                    var isLookup = f.Attribute("lookupentity") is not null;
                    r.Fields[fname] = isLookup
                        ? new DvField((string?)f.Attribute("lookupentityname"), Guid.TryParse(value, out var lg) ? lg : null, (string?)f.Attribute("lookupentityname"))
                        : new DvField(value);
                }
                ds.Add(name.ToLowerInvariant(), r);
                n++;
            }
        }
        ds.SourceNotes.Add($"{source}: Configuration Migration data file, {n} record(s).");
    }

    private static void ReadTableFile(string file, DvDataset ds)
    {
        var entity = EntityForFileName(Path.GetFileNameWithoutExtension(file));
        if (entity is null)
        {
            ds.SourceNotes.Add($"{Path.GetFileName(file)}: file name does not name a PantryGo table, skipped. Rename it to the table's logical name, e.g. cr844_menuitem.csv.");
            return;
        }
        var rows = file.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? XlsxReader.Read(file) : CsvReader.Read(File.ReadAllText(file, Encoding.UTF8));
        if (rows.Count == 0) { ds.SourceNotes.Add($"{Path.GetFileName(file)}: empty."); return; }
        var headers = rows[0].Select(h => h.Trim()).ToArray();
        var count = 0;
        foreach (var row in rows.Skip(1))
        {
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            var r = new DvRecord();
            for (var i = 0; i < headers.Length && i < row.Count; i++)
            {
                var h = headers[i];
                if (h.Length == 0) continue;
                // Excel exports carry the row GUID in a hidden "(Do Not Modify) <Table>" column.
                if (h.StartsWith("(Do Not Modify)", StringComparison.OrdinalIgnoreCase))
                {
                    if (r.Id is null && Guid.TryParse(row[i], out var g) && !h.Contains("Checksum", StringComparison.OrdinalIgnoreCase) && !h.Contains("Modified", StringComparison.OrdinalIgnoreCase)) r.Id = g;
                    continue;
                }
                r.Fields[h] = new DvField(row[i]);
            }
            var pk = r.Text(entity + "id");
            if (r.Id is null && Guid.TryParse(pk, out var pg)) r.Id = pg;
            ds.Add(entity, r);
            count++;
        }
        ds.SourceNotes.Add($"{Path.GetFileName(file)}: {entity}, {count} row(s).");
    }

    public static string? EntityForFileName(string fileName)
    {
        // "Active Menu Items 04-12-2026 10-00-00" -> "activemenuitems04122026100000"
        var norm = new string(fileName.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray()).Replace("_", "");
        // Longest names first so "menuitemmodifiergroup" wins over "menuitem" and "modifiergroup".
        return Tables.SelectMany(t => t.Names.Select(n => (t.Entity, Name: n.Replace("_", ""))))
            .OrderByDescending(x => x.Name.Length)
            .FirstOrDefault(x => norm.Contains(x.Name)).Entity;
    }
}

public static class CsvReader
{
    public static List<List<string>> Read(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        var i = text.Length > 0 && text[0] == '﻿' ? 1 : 0;
        // Excel in some locales writes ';'-separated files: pick the separator from the header line.
        var firstLine = text.Split('\n')[0];
        var sep = firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == sep) { row.Add(sb.ToString()); sb.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(sb.ToString()); sb.Clear();
                rows.Add(row); row = [];
            }
            else sb.Append(c);
        }
        if (sb.Length > 0 || row.Count > 0) { row.Add(sb.ToString()); rows.Add(row); }
        return rows;
    }
}

/// <summary>Minimal reader for the first visible worksheet of an .xlsx file (shared and inline strings, numbers).</summary>
public static class XlsxReader
{
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PR = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Largest uncompressed part read from a workbook (guards against zip bombs).</summary>
    public const long MaxPartBytes = 64L * 1024 * 1024;

    public static List<List<string>> Read(string file)
    {
        using var fs = File.OpenRead(file);
        return Read(fs, null, Path.GetFileName(file));
    }

    /// <summary>Reads the named worksheet (case-insensitive), or the first visible one when <paramref name="sheetName"/> is null or absent.</summary>
    public static List<List<string>> Read(Stream stream, string? sheetName, string displayName = "workbook")
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        XDocument Load(string name)
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"{displayName}: part {name} is missing; this is not a valid .xlsx file.");
            if (entry.Length > MaxPartBytes) throw new InvalidDataException($"{displayName}: the workbook is too large.");
            using var s = entry.Open();
            return XDocument.Load(s); // DTDs are prohibited by default, so no external entities are resolved.
        }
        var shared = zip.GetEntry("xl/sharedStrings.xml") is null ? [] :
            Load("xl/sharedStrings.xml").Root!.Elements(M + "si").Select(si => string.Concat(si.Descendants(M + "t").Select(t => t.Value))).ToList();
        var wb = Load("xl/workbook.xml");
        var rels = Load("xl/_rels/workbook.xml.rels").Root!.Elements(PR + "Relationship").ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!);
        var sheets = wb.Descendants(M + "sheet").ToList();
        // Dataverse exports put the data on the first sheet and a "hiddenSheet" with metadata after it.
        var sheet = (sheetName is null ? null : sheets.FirstOrDefault(s => string.Equals((string?)s.Attribute("name"), sheetName, StringComparison.OrdinalIgnoreCase)))
                    ?? sheets.FirstOrDefault(s => (string?)s.Attribute("state") != "hidden" && (string?)s.Attribute("state") != "veryHidden")
                    ?? throw new InvalidDataException($"{displayName}: no visible worksheet.");
        var target = rels[(string)sheet.Attribute(R + "id")!].TrimStart('/');
        if (!target.StartsWith("xl/")) target = "xl/" + target;
        var rows = new List<List<string>>();
        foreach (var row in Load(target).Descendants(M + "row"))
        {
            // Keep row numbers aligned with Excel's even when empty rows are omitted from the file.
            if (int.TryParse((string?)row.Attribute("r"), out var rn)) while (rows.Count < rn - 1) rows.Add([]);
            var cells = new List<string>();
            foreach (var c in row.Elements(M + "c"))
            {
                var col = ColumnIndex((string?)c.Attribute("r"), cells.Count);
                if (col > 200) continue;
                while (cells.Count < col) cells.Add("");
                var t = (string?)c.Attribute("t");
                var v = c.Element(M + "v")?.Value ?? "";
                cells.Add(t switch
                {
                    "s" => int.TryParse(v, out var idx) && idx < shared.Count ? shared[idx] : "",
                    "inlineStr" => string.Concat(c.Descendants(M + "t").Select(x => x.Value)),
                    "b" => v == "1" ? "True" : "False",
                    _ => v,
                });
            }
            rows.Add(cells);
        }
        return rows;
    }

    private static int ColumnIndex(string? cellRef, int fallback)
    {
        if (string.IsNullOrEmpty(cellRef)) return fallback;
        var n = 0;
        foreach (var ch in cellRef.TakeWhile(char.IsLetter)) n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return n - 1;
    }
}

public sealed class ImportReport
{
    public List<string> Lines { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Errors { get; } = [];
    public Dictionary<string, (int Inserted, int Updated, int Unchanged, int Skipped)> Counts { get; } = new();
    public int ImagesImported { get; set; }
}

/// <summary>
/// Upserts Dataverse rows into the PantryGo database. Keys are the Dataverse auto-numbers (Building_Id, Room_Id, …)
/// so QR codes and links keep their IDs. Only master-data and menu tables are written; identity tables and
/// orders are never touched. Everything runs in one transaction: any error rolls the whole import back.
/// </summary>
public sealed class DataverseImporter(AppDbContext db, int maxImageBytes, DateTime nowUtc)
{
    public const string Actor = "dataverse-import";
    private readonly ImportReport report = new();
    private readonly Dictionary<string, Dictionary<Guid, int>> guidToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, int?>> nameToId = new(StringComparer.OrdinalIgnoreCase);

    public async Task<ImportReport> RunAsync(DvDataset ds, string? imagesDir, bool commit, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await Upsert(ds, "cr844_building", ["cr844_building", "Building"], db.Buildings, r => Id(r, "cr844_building_id", "Building_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_building", "Building");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            return true;
        }, ct);
        await Upsert(ds, "cr844_floor", ["cr844_floor", "Floor"], db.Floors, r => Id(r, "cr844_floor_id", "Floor_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_floor", "Floor");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            return Parent(r, e, "cr844_building", ["cr844_building", "Building"], ["cr844_building_id", "Building_Id"], db.Buildings, id => e.BuildingId = id);
        }, ct);
        await Upsert(ds, "cr844_pantry", ["cr844_pantry", "Pantry"], db.Pantries, r => Id(r, "cr844_pantry_id", "Pantry_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_pantry", "Pantry");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            e.IsDeviceActive = Bool(r, false, "cr844_isdeviceactive", "IsDeviceActive");
            e.Side = Option<PantrySide>(r, "cr844_side", "Side");
            return Parent(r, e, "cr844_floor", ["cr844_floor", "Floor"], ["cr844_floor_id", "Floor_Id"], db.Floors, id => e.FloorId = id);
        }, ct);
        await Upsert(ds, "cr844_room", ["cr844_room", "Room"], db.Rooms, r => Id(r, "cr844_room_id", "Room_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_room", "Room");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            e.SeatNumberAllocated = Bool(r, false, "cr844_seatnumberallocated", "Seat Number Allocated");
            e.LocationType = Option<LocationType>(r, "cr844_locationtype", "Location Type") ?? LocationType.Desk;
            return Parent(r, e, "cr844_floor", ["cr844_floor", "Floor"], ["cr844_floor_id", "Floor_Id"], db.Floors, id => e.FloorId = id)
                 & Parent(r, e, "cr844_pantry", ["cr844_pantry", "Pantry"], ["cr844_pantry_id", "Pantry_Id"], db.Pantries, id => e.PantryId = id);
        }, ct);
        await Upsert(ds, "cr844_seat", ["cr844_seat", "Seat"], db.Seats, r => Id(r, "cr844_seat_id", "Seat_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_seat", "Seat");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            e.LocationType = Option<LocationType>(r, "cr844_locationtype", "Location Type") ?? LocationType.Desk;
            return Parent(r, e, "cr844_room", ["cr844_room", "Room"], ["cr844_room_id", "Room_Id"], db.Rooms, id => e.RoomId = id);
        }, ct);
        await Upsert(ds, "cr844_menucategory", ["cr844_menucategory", "Menu Category"], db.MenuCategories, r => Id(r, "cr844_menucategory_id", "MenuCategory_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_menucategory", "Menu Category");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            return true;
        }, ct);
        await Upsert(ds, "cr844_modifiergroup", ["cr844_modifiergroupname", "Modifier Group Name"], db.ModifierGroups, r => Id(r, "cr844_modifiergroup_id", "ModifierGroup_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_modifiergroupname", "Modifier Group Name");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            e.IsRequired = Bool(r, true, "cr844_isrequired", "IsRequired");
            e.SelectionType = Option<SelectionType>(r, "cr844_selectiontype", "Selection Type") ?? SelectionType.Single;
            e.Description = Trunc(r.Text("cr844_description", "Description"), 100);
            return true;
        }, ct);
        await Upsert(ds, "cr844_modifier", ["cr844_modifiername", "Modifier Name"], db.Modifiers, r => Id(r, "cr844_modifier_id", "Modifier_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_modifiername", "Modifier Name");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            e.Description = Trunc(r.Text("cr844_description", "Description"), 100);
            return Parent(r, e, "cr844_modifiergroup", ["cr844_modifiergroupname", "Modifier Group Name"], ["cr844_modifiergroup_id", "ModifierGroup_Id"], db.ModifierGroups, id => e.ModifierGroupId = id);
        }, ct);
        await Upsert(ds, "cr844_menuitem", ["cr844_menuitem", "Menu Item"], db.MenuItems, r => Id(r, "cr844_menuitem_id", "MenuItem_Id"), (r, e) =>
        {
            e.Name = Name(r, "cr844_menuitem", "Menu Item");
            e.IsActive = Bool(r, true, "cr844_isactive", "IsActive");
            e.Description = Trunc(r.Text("cr844_description", "Description"), 100);
            return Parent(r, e, "cr844_menucategory", ["cr844_menucategory", "Menu Category"], ["cr844_menucategory_id", "MenuCategory_Id"], db.MenuCategories, id => e.MenuCategoryId = id);
        }, ct, allowMissingId: true);
        await Upsert(ds, "cr844_menuitemmodifiergroup", ["cr844_menugroupid", "MenuGroup Id"], db.MenuItemModifierGroups, r => Id(r, "cr844_menugroupid", "MenuGroup Id"), (r, e) =>
        {
            e.IsActive = Bool(r, true, "cr844_iactive", "IsActive");
            e.DisplayOrder = Option<DisplayOrderOption>(r, "cr844_displayorder", "Display Order") is { } d ? (int)d : null;
            return Parent(r, e, "cr844_menuitem", ["cr844_menuitem", "Menu Item"], ["cr844_menuitem_id", "MenuItem_Id"], db.MenuItems, id => e.MenuItemId = id)
                 & Parent(r, e, "cr844_modifiergroup", ["cr844_modifiergroupname", "Modifier Group Name"], ["cr844_modifiergroup_id", "ModifierGroup_Id"], db.ModifierGroups, id => e.ModifierGroupId = id);
        }, ct);

        await ImportImagesAsync(ds, imagesDir, ct);

        foreach (var t in new[] { "cr844_ordermaster", "cr844_orderitemdetail", "cr844_orderitemmodifier" })
            if (ds.Of(t).Count > 0) report.Warnings.Add($"{t}: {ds.Of(t).Count} row(s) found but NOT imported. Order history is not imported by this version; tell us if you want it carried over.");
        var other = ds.Entities.Keys.Where(k => !DataverseReader.Tables.Any(t => t.Entity == k)).ToList();
        if (other.Count > 0) report.Warnings.Add("Ignored tables not used by PantryGo: " + string.Join(", ", other));

        if (report.Errors.Count == 0 && commit) await tx.CommitAsync(ct);
        else await tx.RollbackAsync(ct);
        return report;
    }

    private enum DisplayOrderOption { First = 1, Second = 2, Third = 3, Fourth = 4 }

    private string currentLabel = "";

    private async Task Upsert<T>(DvDataset ds, string entity, string[] nameKeys, DbSet<T> set, Func<DvRecord, int?> idOf, Func<DvRecord, T, bool> apply,
        CancellationToken ct, bool allowMissingId = false) where T : AuditableEntity, new()
    {
        var rows = ds.Of(entity);
        var map = guidToId[entity] = [];
        var names = nameToId[entity] = new(StringComparer.OrdinalIgnoreCase);
        if (rows.Count == 0) { report.Lines.Add($"{entity,-30} no rows in the export"); return; }

        var existing = (await set.ToListAsync(ct)).ToDictionary(e => (int)db.Entry(e).Property("Id").CurrentValue!);
        var nextId = existing.Count == 0 ? 1 : existing.Keys.Max() + 1;
        // Reserve every explicit ID in the export before handing out new ones.
        foreach (var r in rows) if (SafeId(idOf, r) is int x && x >= nextId) nextId = x + 1;
        int ins = 0, upd = 0, same = 0, skip = 0;
        var seen = new HashSet<int>();
        foreach (var r in rows)
        {
            var label = currentLabel = $"{entity} '{DisplayName(r, nameKeys)}'";
            int? id;
            try { id = idOf(r); }
            catch (FormatException ex) { report.Errors.Add($"{label}: {ex.Message}"); skip++; continue; }
            if (id is null)
            {
                if (!allowMissingId) { report.Errors.Add($"{label}: the auto-number ID column is empty."); skip++; continue; }
                id = nextId++;
                report.Warnings.Add($"{label}: no MenuItem_Id in Dataverse; assigned ID {id}.");
            }
            if (!seen.Add(id.Value)) { report.Errors.Add($"{label}: duplicate ID {id} in the export."); skip++; continue; }

            var isNew = !existing.TryGetValue(id.Value, out var e);
            e ??= new T();
            if (isNew) db.Entry(e).Property("Id").CurrentValue = id.Value;
            bool ok;
            try { ok = apply(r, e); }
            catch (FormatException ex) { report.Errors.Add($"{label}: {ex.Message}"); ok = false; }
            if (!ok) { skip++; if (!isNew) db.Entry(e).State = EntityState.Unchanged; continue; }

            if (r.Id is Guid g) map[g] = id.Value;
            var nm = DisplayName(r, nameKeys);
            names[nm] = names.ContainsKey(nm) ? null : id.Value; // null marks an ambiguous name
            if (isNew)
            {
                e.CreatedAtUtc = Date(r, "createdon", "Created On") ?? nowUtc;
                e.CreatedBy = Actor;
                set.Add(e);
                ins++;
            }
            else
            {
                db.ChangeTracker.DetectChanges();
                if (db.Entry(e).State == EntityState.Modified) { e.ModifiedAtUtc = nowUtc; e.ModifiedBy = Actor; upd++; }
                else same++;
            }
        }
        if (report.Errors.Count == 0) await SqlIdentity.SaveAsync(db, typeof(T), explicitIds: ins > 0, ct);
        report.Counts[entity] = (ins, upd, same, skip);
        report.Lines.Add($"{entity,-30} {rows.Count,4} row(s): {ins} new, {upd} updated, {same} unchanged, {skip} skipped");
    }

    private static int? SafeId(Func<DvRecord, int?> idOf, DvRecord r) { try { return idOf(r); } catch (FormatException) { return null; } }

    /// <summary>Sets a foreign key from the parent's auto-number (calculated *_Id column), its GUID (CMT lookup) or, failing those, its unique name.</summary>
    private bool Parent<T>(DvRecord r, AuditableEntity child, string parentEntity, string[] lookupKeys, string[] idKeys, DbSet<T> parents, Action<int> set) where T : class
    {
        int? id = null;
        var idText = r.Text(idKeys);
        if (!string.IsNullOrEmpty(idText)) id = ParseAutoNumber(idText);
        var lookup = r.Get(lookupKeys);
        if (id is null && lookup?.LookupId is Guid g && guidToId.TryGetValue(parentEntity, out var gm) && gm.TryGetValue(g, out var byGuid)) id = byGuid;
        if (id is null && lookup is { LookupId: null, Value: { Length: > 0 } nm })
        {
            if (Guid.TryParse(nm, out var g2) && guidToId.TryGetValue(parentEntity, out var gm2) && gm2.TryGetValue(g2, out var byGuid2)) id = byGuid2;
            else if (nameToId.TryGetValue(parentEntity, out var nmap) && nmap.TryGetValue(nm.Trim(), out var byName))
            {
                if (byName is null) { report.Errors.Add($"{Label(r)}: parent {parentEntity} '{nm}' is ambiguous (several rows share that name); include the {idKeys.Last()} column."); return false; }
                id = byName;
            }
        }
        if (id is null)
        {
            report.Errors.Add($"{Label(r)}: cannot find its {parentEntity} ({(lookup?.Value ?? lookup?.LookupId?.ToString() ?? idText ?? "empty")}).");
            return false;
        }
        var exists = guidToId[parentEntity].ContainsValue(id.Value) || parents.Find(id.Value) is not null;
        if (!exists) { report.Errors.Add($"{Label(r)}: its {parentEntity} with ID {id} is neither in the export nor in the database."); return false; }
        set(id.Value);
        return true;
    }

    private async Task ImportImagesAsync(DvDataset ds, string? imagesDir, CancellationToken ct)
    {
        if (report.Errors.Count > 0) return;
        var items = guidToId["cr844_menuitem"];
        var candidates = new Dictionary<int, (byte[] Data, DateTime When, string Source)>();
        void Offer(int itemId, byte[] data, DateTime when, string source)
        {
            if (data.Length > maxImageBytes) { report.Warnings.Add($"{source}: image larger than {maxImageBytes / 1024} KB, skipped."); return; }
            if (ImageSignature.Detect(data) is null) { report.Warnings.Add($"{source}: not a JPEG/PNG/GIF/WebP image, skipped."); return; }
            if (!candidates.TryGetValue(itemId, out var cur) || when >= cur.When) candidates[itemId] = (data, when, source);
        }

        // 1) Notes (annotation) attached to menu items — how the Power Pages templates load the images.
        foreach (var n in ds.Of("annotation"))
        {
            var obj = n.Get("objectid");
            if (obj?.LookupId is not Guid owner || !items.TryGetValue(owner, out var itemId)) continue;
            var body = n.Text("documentbody");
            if (string.IsNullOrEmpty(body)) continue;
            byte[] data;
            try { data = Convert.FromBase64String(body); } catch (FormatException) { report.Warnings.Add($"note on menu item {itemId}: documentbody is not base64, skipped."); continue; }
            Offer(itemId, data, Date(n, "modifiedon") ?? Date(n, "createdon") ?? DateTime.MinValue, $"note '{n.Text("filename")}' on menu item {itemId}");
        }
        // 2) The Menu Image text column, if it holds a data: URI or base64 image.
        foreach (var r in ds.Of("cr844_menuitem"))
        {
            var v = r.Text("cr844_menuimage", "Menu Image");
            if (string.IsNullOrEmpty(v) || r.Id is not Guid g || !items.TryGetValue(g, out var itemId)) continue;
            if (v.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { report.Warnings.Add($"menu item {itemId}: Menu Image is a URL ({v}); download it into the --images folder to import it."); continue; }
            var b64 = v.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? v[(v.IndexOf(',') + 1)..] : v;
            try { Offer(itemId, Convert.FromBase64String(b64), DateTime.MinValue, $"Menu Image column of menu item {itemId}"); }
            catch (FormatException) { report.Warnings.Add($"menu item {itemId}: Menu Image column is not an image, skipped."); }
        }
        // 3) A folder of files named <MenuItem_Id>.<ext> (e.g. 0012.png) or exactly after the item name.
        if (imagesDir is not null)
        {
            var byName = nameToId["cr844_menuitem"];
            foreach (var f in Directory.GetFiles(imagesDir))
            {
                var stem = Path.GetFileNameWithoutExtension(f);
                int? itemId = stem.All(char.IsDigit) && stem.Length > 0 ? int.Parse(stem, CultureInfo.InvariantCulture)
                    : byName.TryGetValue(stem, out var x) ? x : null;
                if (itemId is null || await db.MenuItems.FindAsync([itemId.Value], ct) is null)
                {
                    report.Warnings.Add($"image file {Path.GetFileName(f)}: no menu item with that ID or name, skipped.");
                    continue;
                }
                Offer(itemId.Value, await File.ReadAllBytesAsync(f, ct), DateTime.MaxValue, $"file {Path.GetFileName(f)}");
            }
        }

        foreach (var (itemId, c) in candidates)
        {
            var img = await db.MenuItemImages.FindAsync([itemId], ct);
            if (img is not null && img.Data.AsSpan().SequenceEqual(c.Data)) continue;
            if (img is null) db.MenuItemImages.Add(img = new MenuItemImage { MenuItemId = itemId });
            img.Data = c.Data;
            img.ContentType = ImageSignature.Detect(c.Data)!;
            img.UpdatedAtUtc = nowUtc;
            report.ImagesImported++;
        }
        await db.SaveChangesAsync(ct);
        report.Lines.Add($"{"menu item images",-30} {candidates.Count,4} found: {report.ImagesImported} new or changed");
    }

    // ----- value helpers -----
    private static string DisplayName(DvRecord r, string[] nameKeys) => r.Text(nameKeys) ?? r.Id?.ToString() ?? "?";

    private string Label(DvRecord r) => currentLabel;

    private static string Name(DvRecord r, params string[] keys)
    {
        var v = r.Get(keys);
        // In CMT files a lookup and a name can share a logical name only across tables, so the value here is text.
        var s = (v?.LookupId is null ? v?.Value : null)?.Trim();
        if (string.IsNullOrEmpty(s)) throw new FormatException($"the name column ({keys[0]}) is empty.");
        return s.Length > 850 ? s[..850] : s;
    }

    private static string? Trunc(string? s, int max) => string.IsNullOrEmpty(s) ? null : s.Length > max ? s[..max] : s;

    public static int? ParseAutoNumber(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length == 0 || digits.Length > 9) throw new FormatException($"'{s}' is not a Dataverse auto-number.");
        var n = int.Parse(digits, CultureInfo.InvariantCulture);
        return n > 0 ? n : throw new FormatException($"'{s}' is not a positive auto-number.");
    }

    private static int? Id(DvRecord r, params string[] keys) => ParseAutoNumber(r.Text(keys));

    private static bool Bool(DvRecord r, bool fallback, params string[] keys)
    {
        var v = r.Text(keys);
        if (string.IsNullOrEmpty(v)) return fallback;
        return v.ToLowerInvariant() switch
        {
            "true" or "1" or "yes" or "y" => true,
            "false" or "0" or "no" or "n" => false,
            _ => throw new FormatException($"'{v}' in {keys[0]} is not Yes/No."),
        };
    }

    private static TEnum? Option<TEnum>(DvRecord r, params string[] keys) where TEnum : struct, Enum
    {
        var v = r.Text(keys);
        if (string.IsNullOrEmpty(v)) return null;
        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && Enum.IsDefined(typeof(TEnum), n)) return (TEnum)(object)n;
        var compact = v.Replace(" ", "");
        if (Enum.TryParse<TEnum>(compact, ignoreCase: true, out var e) && Enum.IsDefined(e)) return e;
        throw new FormatException($"'{v}' in {keys[0]} is not a valid {typeof(TEnum).Name}.");
    }

    private static DateTime? Date(DvRecord r, params string[] keys) =>
        DateTime.TryParse(r.Text(keys), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}

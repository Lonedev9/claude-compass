using System.IO.Compression;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Domain;
using PantryGo.Web.Infrastructure;

namespace PantryGo.Tests;

/// <summary>
/// Dataverse import. ALL DATA HERE IS SYNTHETIC test data shaped like a Configuration Migration Tool
/// export or a Dataverse Excel/CSV export of the cr844_* tables — it is not the real PantryGo menu.
/// </summary>
public sealed class ImportTests : IDisposable
{
    private const string Png1x1 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
    private static readonly DateTime Now = new(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pantrygo-import-" + Guid.NewGuid().ToString("N"));

    public ImportTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static readonly Guid Bld = Guid.NewGuid(), Flr = Guid.NewGuid(), Pan = Guid.NewGuid(), Rm = Guid.NewGuid(), Cat = Guid.NewGuid(),
        Item = Guid.NewGuid(), ItemNoId = Guid.NewGuid(), Grp = Guid.NewGuid(), Mod = Guid.NewGuid(), Link = Guid.NewGuid();

    private static XElement F(string name, string value) => new("field", new XAttribute("name", name), new XAttribute("value", value));
    private static XElement L(string name, Guid id, string entity, string display) =>
        new("field", new XAttribute("name", name), new XAttribute("value", id), new XAttribute("lookupentity", entity), new XAttribute("lookupentityname", display));
    private static XElement Rec(Guid id, params XElement[] fields) => new("record", new XAttribute("id", id), fields);
    private static XElement Ent(string name, params XElement[] records) => new("entity", new XAttribute("name", name), new XElement("records", records));

    /// <summary>A synthetic CMT data.xml. Lookups carry GUIDs only (CMT omits calculated *_Id columns).</summary>
    private static XDocument CmtDoc(string roomName = "Synthetic Room A", Guid? roomPantry = null) => new(new XElement("entities",
        Ent("cr844_building", Rec(Bld, F("cr844_building", "Synthetic Tower"), F("cr844_building_id", "0003"), F("cr844_isactive", "True"))),
        Ent("cr844_floor", Rec(Flr, F("cr844_floor", "Synthetic L1"), F("cr844_floor_id", "0005"), F("cr844_isactive", "True"), L("cr844_building", Bld, "cr844_building", "Synthetic Tower"))),
        Ent("cr844_pantry", Rec(Pan, F("cr844_pantry", "Synthetic Pantry"), F("cr844_pantry_id", "0002"), F("cr844_isactive", "True"), F("cr844_side", "3"), F("cr844_isdeviceactive", "False"), L("cr844_floor", Flr, "cr844_floor", "Synthetic L1"))),
        Ent("cr844_room", Rec(Rm, F("cr844_room", roomName), F("cr844_room_id", "0042"), F("cr844_isactive", "True"), F("cr844_locationtype", "3"), F("cr844_seatnumberallocated", "True"),
            L("cr844_floor", Flr, "cr844_floor", "Synthetic L1"), L("cr844_pantry", roomPantry ?? Pan, "cr844_pantry", "Synthetic Pantry"))),
        Ent("cr844_menucategory", Rec(Cat, F("cr844_menucategory", "Synthetic Hot"), F("cr844_menucategory_id", "0001"), F("cr844_isactive", "True"))),
        Ent("cr844_modifiergroup", Rec(Grp, F("cr844_modifiergroupname", "Synthetic Milk"), F("cr844_modifiergroup_id", "0007"), F("cr844_isactive", "True"), F("cr844_isrequired", "False"), F("cr844_selectiontype", "2"))),
        Ent("cr844_modifier", Rec(Mod, F("cr844_modifiername", "Synthetic Oat"), F("cr844_modifier_id", "0011"), F("cr844_isactive", "True"), L("cr844_modifiergroupname", Grp, "cr844_modifiergroup", "Synthetic Milk"))),
        Ent("cr844_menuitem",
            Rec(Item, F("cr844_menuitem", "Synthetic Latte"), F("cr844_menuitem_id", "0009"), F("cr844_isactive", "True"), F("cr844_description", "Test only"), L("cr844_menucategory", Cat, "cr844_menucategory", "Synthetic Hot")),
            Rec(ItemNoId, F("cr844_menuitem", "Synthetic Tea"), F("cr844_isactive", "False"), L("cr844_menucategory", Cat, "cr844_menucategory", "Synthetic Hot"))),
        Ent("cr844_menuitemmodifiergroup", Rec(Link, F("cr844_menugroupid", "00004"), F("cr844_iactive", "True"), F("cr844_displayorder", "2"),
            L("cr844_menuitem", Item, "cr844_menuitem", "Synthetic Latte"), L("cr844_modifiergroupname", Grp, "cr844_modifiergroup", "Synthetic Milk"))),
        Ent("annotation", Rec(Guid.NewGuid(), F("filename", "latte.png"), F("mimetype", "image/png"), F("documentbody", Png1x1), F("isdocument", "True"),
            L("objectid", Item, "cr844_menuitem", "Synthetic Latte"))),
        Ent("cr844_ordermaster", Rec(Guid.NewGuid(), F("cr844_orderid", "01001")))));

    private static async Task<ImportReport> Import(TestDb t, DvDataset ds, bool commit = true, string? images = null)
    {
        await using var db = t.NewContext();
        return await new DataverseImporter(db, 2 * 1024 * 1024, Now).RunAsync(ds, images, commit);
    }

    private static void NoErrors(ImportReport r) => Assert.True(r.Errors.Count == 0, string.Join("\n", r.Errors));

    private static DvDataset Cmt(XDocument doc) { var ds = new DvDataset(); DataverseReader.ReadCmtXml(doc, ds, "test"); return ds; }

    [DbFact]
    public async Task Cmt_export_is_imported_with_dataverse_ids_lookups_options_and_note_images()
    {
        await using var t = await TestDb.CreateAsync(seed: false);
        var r = await Import(t, Cmt(CmtDoc()));
        NoErrors(r);

        await using var db = t.NewContext();
        var room = await db.Rooms.Include(x => x.Pantry).Include(x => x.Floor).ThenInclude(f => f!.Building).SingleAsync();
        Assert.Equal(42, room.Id);                       // Room_Id kept, so reprinted QR codes keep the same RoomID
        Assert.Equal(2, room.PantryId);
        Assert.Equal(5, room.FloorId);
        Assert.Equal(3, room.Floor!.BuildingId);
        Assert.Equal(LocationType.MeetingRoom, room.LocationType);
        Assert.True(room.SeatNumberAllocated);
        Assert.Equal(PantrySide.East, room.Pantry!.Side);
        Assert.Equal(Web.Infrastructure.DataverseImporter.Actor, room.CreatedBy);

        var group = await db.ModifierGroups.SingleAsync();
        Assert.Equal((7, false, SelectionType.Multiple), (group.Id, group.IsRequired, group.SelectionType));
        Assert.Equal(7, (await db.Modifiers.SingleAsync()).ModifierGroupId);
        var link = await db.MenuItemModifierGroups.SingleAsync();
        Assert.Equal((4, 9, 7, 2), (link.Id, link.MenuItemId, link.ModifierGroupId, link.DisplayOrder ?? 0));

        var items = await db.MenuItems.OrderBy(i => i.Id).ToListAsync();
        Assert.Equal(new[] { 9, 10 }, items.Select(i => i.Id));  // the item without MenuItem_Id gets the next free ID
        Assert.False(items[1].IsActive);
        Assert.Contains(r.Warnings, w => w.Contains("Synthetic Tea") && w.Contains("assigned ID 10"));
        var img = await db.MenuItemImages.SingleAsync();
        Assert.Equal((9, "image/png"), (img.MenuItemId, img.ContentType));
        Assert.Contains(r.Warnings, w => w.Contains("cr844_ordermaster") && w.Contains("NOT imported"));
        Assert.Equal(0, await db.Orders.CountAsync());
    }

    [DbFact]
    public async Task Import_is_idempotent_and_updates_changed_rows()
    {
        await using var t = await TestDb.CreateAsync(seed: false);
        NoErrors(await Import(t, Cmt(CmtDoc())));

        var again = await Import(t, Cmt(CmtDoc()));
        NoErrors(again);
        Assert.Equal((0, 0, 1, 0), again.Counts["cr844_room"]);
        Assert.Equal(0, again.ImagesImported);

        var renamed = await Import(t, Cmt(CmtDoc(roomName: "Synthetic Room B")));
        NoErrors(renamed);
        Assert.Equal((0, 1, 0, 0), renamed.Counts["cr844_room"]);
        await using var db = t.NewContext();
        var room = await db.Rooms.SingleAsync();
        Assert.Equal(("Synthetic Room B", DataverseImporter.Actor), (room.Name, room.ModifiedBy));
    }

    [DbFact]
    public async Task Any_error_rolls_back_everything_and_dry_run_writes_nothing()
    {
        await using var t = await TestDb.CreateAsync(seed: false);
        var bad = await Import(t, Cmt(CmtDoc(roomPantry: Guid.NewGuid())));
        Assert.Contains(bad.Errors, e => e.Contains("Synthetic Room A") && e.Contains("cr844_pantry"));
        await using (var db = t.NewContext()) Assert.Equal(0, await db.Buildings.CountAsync());

        var dry = await Import(t, Cmt(CmtDoc()), commit: false);
        NoErrors(dry);
        Assert.Equal((1, 0, 0, 0), dry.Counts["cr844_building"]);
        await using (var db = t.NewContext()) Assert.Equal(0, await db.Buildings.CountAsync());
    }

    [DbFact]
    public async Task Existing_demo_ids_are_updated_in_place_not_duplicated()
    {
        await using var t = await TestDb.CreateAsync(seed: true);
        int before;
        await using (var db = t.NewContext()) before = await db.Buildings.CountAsync();
        var doc = new XDocument(new XElement("entities",
            Ent("cr844_building", Rec(Guid.NewGuid(), F("cr844_building", "Synthetic Renamed"), F("cr844_building_id", "0001"), F("cr844_isactive", "True")))));
        var r = await Import(t, Cmt(doc));
        NoErrors(r);
        await using var db2 = t.NewContext();
        Assert.Equal(before, await db2.Buildings.CountAsync());
        Assert.Equal("Synthetic Renamed", (await db2.Buildings.FindAsync(1))!.Name);
    }

    [DbFact]
    public async Task Excel_style_csv_folder_with_display_names_and_name_lookups_imports()
    {
        // Dataverse "Export to Excel"/CSV: display-name headers, Yes/No, option labels, lookups as names, a hidden GUID column.
        File.WriteAllText(Path.Combine(_dir, "Active Buildings 04-12-2026.csv"), "(Do Not Modify) Building,Building,Building_Id,IsActive\n" + Guid.NewGuid() + ",Synthetic Tower,0001,Yes\n");
        File.WriteAllText(Path.Combine(_dir, "cr844_floor.csv"), "Floor,Floor_Id,Building,IsActive\nSynthetic L1,0001,Synthetic Tower,Yes\n");
        File.WriteAllText(Path.Combine(_dir, "Pantries.csv"), "Pantry,Pantry_Id,Floor,Side,IsActive,IsDeviceActive\nSynthetic Pantry,0001,Synthetic L1,North,Yes,No\n");
        File.WriteAllText(Path.Combine(_dir, "Rooms.csv"), "Room,Room_Id,Floor,Pantry,Location Type,Seat Number Allocated,IsActive\n\"Synthetic Room, Big\",0007,Synthetic L1,Synthetic Pantry,Meeting Room,No,Yes\n");
        File.WriteAllText(Path.Combine(_dir, "Menu Categories.csv"), "Menu Category,MenuCategory_Id,IsActive\nSynthetic Cold,0001,Yes\n");
        File.WriteAllText(Path.Combine(_dir, "Menu Items.csv"), "Menu Item,MenuItem_Id,Menu Category,Description,IsActive\nSynthetic Juice,0003,Synthetic Cold,,Yes\n");
        File.WriteAllText(Path.Combine(_dir, "Modifier Groups.csv"), "Modifier Group Name,ModifierGroup_Id,IsRequired,Selection Type,IsActive\nSynthetic Ice,0001,Yes,Single,Yes\n");
        File.WriteAllText(Path.Combine(_dir, "Modifiers.csv"), "Modifier Name,Modifier_Id,Modifier Group Name,IsActive\nSynthetic With Ice,0001,Synthetic Ice,Yes\n");
        File.WriteAllText(Path.Combine(_dir, "Menu Item Modifier Groups.csv"), "MenuGroup Id,Menu Item,Modifier Group Name,Display Order,IsActive\n00001,Synthetic Juice,Synthetic Ice,First,Yes\n");
        var images = Directory.CreateDirectory(Path.Combine(_dir, "img")).FullName;
        File.WriteAllBytes(Path.Combine(images, "0003.png"), Convert.FromBase64String(Png1x1));
        File.WriteAllText(Path.Combine(images, "unknown.png"), "not an image");

        await using var t = await TestDb.CreateAsync(seed: false);
        var ds = DataverseReader.Load(_dir);
        var r = await Import(t, ds, images: images);
        NoErrors(r);
        await using var db = t.NewContext();
        var room = await db.Rooms.SingleAsync();
        Assert.Equal((7, "Synthetic Room, Big", LocationType.MeetingRoom, 1), (room.Id, room.Name, room.LocationType, room.PantryId));
        Assert.Equal(PantrySide.North, (await db.Pantries.SingleAsync()).Side);
        var link = await db.MenuItemModifierGroups.SingleAsync();
        Assert.Equal((3, 1, 1), (link.MenuItemId, link.ModifierGroupId, link.DisplayOrder ?? 0));
        Assert.Equal(3, (await db.MenuItemImages.SingleAsync()).MenuItemId);
        Assert.Contains(r.Warnings, w => w.Contains("unknown.png"));
    }

    [DbTheory]
    [InlineData("cr844_menuitem.csv", "cr844_menuitem")]
    [InlineData("Active Menu Item Modifier Groups 04-12-2026 10-00-00 AM", "cr844_menuitemmodifiergroup")]
    [InlineData("Modifier Groups", "cr844_modifiergroup")]
    [InlineData("Modifiers", "cr844_modifier")]
    [InlineData("Menu Items", "cr844_menuitem")]
    [InlineData("Seat-Location", "cr844_seat")]
    [InlineData("readme", null)]
    public void Table_files_are_recognised_by_name(string file, string? entity) =>
        Assert.Equal(entity, DataverseReader.EntityForFileName(Path.GetFileNameWithoutExtension(file)));

    [DbFact]
    public void Cmt_zip_is_read()
    {
        var zip = Path.Combine(_dir, "data.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var s = z.CreateEntry("data.xml").Open()) CmtDoc().Save(s);
        var ds = DataverseReader.Load(zip);
        Assert.Equal(2, ds.Of("cr844_menuitem").Count);
        Assert.Single(ds.Of("annotation"));
    }

    [DbTheory]
    [InlineData("0042", 42)]
    [InlineData("RM-0007", 7)]
    [InlineData("", null)]
    public void Auto_numbers_parse(string text, int? expected) => Assert.Equal(expected, DataverseImporter.ParseAutoNumber(text));
}

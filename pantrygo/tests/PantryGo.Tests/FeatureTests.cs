using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Infrastructure;
using PantryGo.Web.Services;

namespace PantryGo.Tests;

internal static class Http
{
    public static string Token(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

    public static async Task<HttpClient> SignIn(AppFactory f, string user, string password)
    {
        var c = f.Client();
        var page = await (await c.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var res = await c.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = user, ["Password"] = password, ["__RequestVerificationToken"] = Token(page),
        }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return c;
    }

    public static async Task<string> TokenFrom(HttpClient c, string url)
    {
        var res = await c.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return Token(await res.Content.ReadAsStringAsync());
    }

    public static async Task<HttpResponseMessage> PostFile(HttpClient c, string url, string field, byte[] data, string fileName, string? token,
        Dictionary<string, string>? extra = null)
    {
        var form = new MultipartFormDataContent();
        if (token is not null) form.Add(new StringContent(token), "__RequestVerificationToken");
        foreach (var (k, v) in extra ?? []) form.Add(new StringContent(v), k);
        form.Add(new ByteArrayContent(data), field, fileName);
        return await c.PostAsync(url, form);
    }

    public static Task<HttpResponseMessage> PostForm(HttpClient c, string url, string token, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = token;
        return c.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    public static string Hidden(string html, string name) =>
        WebUtility.HtmlDecode(Regex.Match(html, $"name=\"{name}\" value=\"([^\"]*)\"").Groups[1].Value);
}

/// <summary>Small image helpers: a minimal grayscale PNG encoder (for non-QR and tiny images).</summary>
internal static class Images
{
    public static byte[] GrayPng(int w, int h, Func<int, int, byte> pixel)
    {
        using var raw = new MemoryStream();
        for (var y = 0; y < h; y++) { raw.WriteByte(0); for (var x = 0; x < w; x++) raw.WriteByte(pixel(x, y)); }
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Fastest, true)) raw.WriteTo(zs);
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BE(ihdr, 0, w); BE(ihdr, 4, h); ihdr[8] = 8; ihdr[9] = 0;
        Chunk(png, "IHDR", ihdr); Chunk(png, "IDAT", z.ToArray()); Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void BE(byte[] b, int o, int v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BE(len, 0, data.Length); s.Write(len);
        var td = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        s.Write(td);
        var crc = new byte[4]; BE(crc, 0, (int)Crc32(td)); s.Write(crc);
    }

    private static uint Crc32(byte[] d)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in d) { c ^= b; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; }
        return ~c;
    }
}

public class BrandedQrInspectTests
{
    private static BrandedQrService Service(TestDb t, AppDbContext db) =>
        new(db, new LocationService(db, Options.Create(t.Options)), Options.Create(t.Options));

    [Fact]
    public async Task Inspect_classifies_matching_other_and_same_room_links()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var svc = Service(t, db);
        var loc = new LocationService(db, Options.Create(t.Options));
        var room = await db.Rooms.Include(r => r.Pantry).Include(r => r.Floor).ThenInclude(f => f!.Building).OrderBy(r => r.Id).FirstAsync();
        var url = loc.BuildOrderUrl(room, "https://pantry.example");

        var ok = svc.Inspect(QrCodeService.Png(url), url, room.Id);
        Assert.True(ok.IsValidImage);
        Assert.Equal("image/png", ok.ContentType);
        Assert.Equal(url, ok.DecodedText);
        Assert.Equal(QrVerification.Matches, ok.Verification);

        var otherHost = svc.Inspect(QrCodeService.Png(loc.BuildOrderUrl(room, "https://old-host.example")), url, room.Id);
        Assert.Equal(QrVerification.SameRoomDifferentLink, otherHost.Verification);

        var other = svc.Inspect(QrCodeService.Png("https://example.com/promo"), url, room.Id);
        Assert.Equal(QrVerification.DifferentLink, other.Verification);
        Assert.Equal("https://example.com/promo", other.DecodedText);

        var otherRoom = svc.Inspect(QrCodeService.Png(loc.BuildOrderUrl(room, "https://pantry.example").Replace("pantry.example", "x.example")), url, room.Id + 999);
        Assert.Equal(QrVerification.DifferentLink, otherRoom.Verification);
    }

    [Fact]
    public async Task Inspect_rejects_wrong_type_tiny_huge_and_flags_unreadable()
    {
        await using var t = await TestDb.CreateAsync(seed: false);
        await using var db = t.NewContext();
        var svc = Service(t, db);

        var blank = svc.Inspect(Images.GrayPng(200, 200, (_, _) => 255), "https://x/Order/Order-Now", 1);
        Assert.True(blank.IsValidImage);
        Assert.Equal(QrVerification.Unreadable, blank.Verification);
        Assert.Null(blank.DecodedText);

        Assert.False(svc.Inspect(Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), "u", 1).IsValidImage);
        Assert.False(svc.Inspect(Encoding.UTF8.GetBytes("GIF89a......"), "u", 1).IsValidImage);
        Assert.Contains("too small", svc.Inspect(Images.GrayPng(32, 32, (_, _) => 0), "u", 1).Error);
        var big = new byte[t.Options.MaxImageBytes + 1];
        QrCodeService.Png("x").CopyTo(big, 0);
        Assert.False(svc.Inspect(big, "u", 1).IsValidImage);
        // A PNG signature followed by garbage is rejected, not thrown.
        var broken = QrCodeService.Png("hello")[..40];
        Assert.False(svc.Inspect(broken, "u", 1).IsValidImage);
    }
}

public class LocationExcelTests
{
    private static LocationExcelService Service(TestDb t, AppDbContext db) => new(db, new LocationService(db, Options.Create(t.Options)));

    /// <summary>Reads a sheet, lets the test change the rows (header is row 0), and writes a new workbook.</summary>
    private static byte[] Edit(byte[] workbook, string sheet, Action<List<List<string>>> change)
    {
        var rows = XlsxReader.Read(new MemoryStream(workbook), sheet);
        change(rows);
        var s = new XlsxSheet(sheet);
        s.Headers.AddRange(rows[0]);
        foreach (var r in rows.Skip(1)) s.Rows.Add(r.Cast<object?>().ToArray());
        return XlsxWriter.Write([s]);
    }

    private static int Col(List<List<string>> rows, string header) => rows[0].FindIndex(h => h == header);

    [Fact]
    public async Task Export_then_import_unchanged_creates_no_duplicates()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var svc = Service(t, db);
        var rooms = await db.Rooms.CountAsync();
        var seats = await db.Seats.CountAsync();

        var plan = await svc.PlanAsync("Rooms", new MemoryStream(await svc.ExportRoomsAsync("https://h", false)));
        Assert.Empty(plan.Errors);
        Assert.Equal((0, 0, rooms), (plan.New, plan.Changed, plan.Unchanged));
        Assert.False(plan.CanApply);

        var seatPlan = await svc.PlanAsync("Seats", new MemoryStream(await svc.ExportSeatsAsync("https://h", false)));
        Assert.Empty(seatPlan.Errors);
        Assert.Equal((0, 0, seats), (seatPlan.New, seatPlan.Changed, seatPlan.Unchanged));
    }

    [Fact]
    public async Task Import_updates_by_id_adds_new_rows_and_never_deletes()
    {
        await using var t = await TestDb.CreateAsync();
        int targetId, total, floorId, pantryId;
        byte[] file;
        await using (var db = t.NewContext())
        {
            var svc = Service(t, db);
            total = await db.Rooms.CountAsync();
            var target = await db.Rooms.OrderBy(r => r.Id).FirstAsync();
            (targetId, floorId, pantryId) = (target.Id, target.FloorId, target.PantryId);
            file = Edit(await svc.ExportRoomsAsync("https://h", false), "Rooms", rows =>
            {
                var keep = rows.Take(1).Concat(rows.Skip(1).Where(r => r[0] == targetId.ToString())).ToList();
                keep[1][Col(rows, "Room Name")] = "Renamed Room";
                keep[1][Col(rows, "Active")] = "No";
                var n = Enumerable.Repeat("", rows[0].Count).ToList();
                n[Col(rows, "Room Name")] = "Brand New Room"; n[Col(rows, "Floor ID")] = floorId.ToString();
                n[Col(rows, "Pantry ID")] = pantryId.ToString(); n[Col(rows, "Location Type")] = "Meeting Room";
                keep.Add(n);
                rows.Clear(); rows.AddRange(keep);
            });
        }
        await using (var db = t.NewContext())
        {
            var svc = Service(t, db);
            var plan = await svc.PlanAsync("Rooms", new MemoryStream(file));
            Assert.Empty(plan.Errors);
            Assert.Equal((1, 1, 0), (plan.New, plan.Changed, plan.Unchanged));
            Assert.Contains(plan.Rows.Single(r => r.Kind == RowChangeKind.Changed).Changes, c => c.StartsWith("Name:"));
            var (applied, ok, problem) = await svc.ApplyAsync("Rooms", new MemoryStream(file), plan.Fingerprint);
            Assert.True(ok, problem);
        }
        await using (var db = t.NewContext())
        {
            Assert.Equal(total + 1, await db.Rooms.CountAsync()); // nothing deleted although the file had only 2 rows
            var r = await db.Rooms.FindAsync(targetId);
            Assert.Equal(("Renamed Room", false), (r!.Name, r.IsActive));
            var added = await db.Rooms.SingleAsync(x => x.Name == "Brand New Room");
            Assert.Equal((LocationType.MeetingRoom, true, false), (added.LocationType, added.IsActive, added.SeatNumberAllocated));
            // Re-importing the same file adds nothing more for the row that now has... no ID: the plan warns about the duplicate name.
            var again = await Service(t, db).PlanAsync("Rooms", new MemoryStream(file));
            Assert.Contains(again.Warnings, w => w.Contains("already exists"));
        }
    }

    [Fact]
    public async Task Any_error_means_nothing_is_applied()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var svc = Service(t, db);
        var first = await db.Rooms.AsNoTracking().OrderBy(r => r.Id).FirstAsync();
        for (var i = 0; i < 5; i++) db.Rooms.Add(new Room { Name = $"Extra {i}", FloorId = first.FloorId, PantryId = first.PantryId, LocationType = LocationType.Desk });
        await db.SaveChangesAsync();
        var file = Edit(await svc.ExportRoomsAsync("https://h", false), "Rooms", rows =>
        {
            rows[1][Col(rows, "Room Name")] = "Valid change";          // a valid change…
            rows[2][Col(rows, "Location Type")] = "Spaceship";         // …and errors on other rows
            rows[3][0] = "999999";
            rows[3][Col(rows, "Floor ID")] = "abc";
            rows[4][0] = rows[1][0];
        });
        var plan = await svc.PlanAsync("Rooms", new MemoryStream(file));
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Errors, e => e.RowNumber == 3 && e.Message.Contains("Spaceship"));
        Assert.Contains(plan.Errors, e => e.RowNumber == 4 && e.Message.Contains("does not exist"));
        Assert.Contains(plan.Errors, e => e.Message.Contains("more than once"));
        Assert.Contains(plan.Errors, e => e.RowNumber == 4 && e.Message.Contains("not a valid ID"));
        var (_, ok, _) = await svc.ApplyAsync("Rooms", new MemoryStream(file), plan.Fingerprint);
        Assert.False(ok);
        await using var check = t.NewContext();
        Assert.Equal(first.Name, (await check.Rooms.FindAsync(first.Id))!.Name);
    }

    [Fact]
    public async Task Apply_refuses_when_data_changed_since_preview_and_rejects_bad_files()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var svc = Service(t, db);
        var file = Edit(await svc.ExportSeatsAsync("https://h", false), "Seats", rows => rows[1][Col(rows, "Seat Name")] = "S-new");
        var plan = await svc.PlanAsync("Seats", new MemoryStream(file));
        Assert.True(plan.CanApply);
        var (_, ok, problem) = await svc.ApplyAsync("Seats", new MemoryStream(file), "not-the-previewed-fingerprint");
        Assert.False(ok);
        Assert.Contains("changed since the preview", problem);

        var junk = await svc.PlanAsync("Seats", new MemoryStream(Encoding.UTF8.GetBytes("not a zip")));
        Assert.Single(junk.Errors);
        var wrongSheet = await svc.PlanAsync("Seats", new MemoryStream(await svc.ExportRoomsAsync("https://h", false)));
        Assert.NotEmpty(wrongSheet.Errors); // a rooms workbook has no Seat columns
    }

    [Fact]
    public async Task Template_has_headers_instructions_and_lists()
    {
        await using var t = await TestDb.CreateAsync();
        await using var db = t.NewContext();
        var bytes = await Service(t, db).ExportRoomsAsync("https://h", true);
        var rooms = XlsxReader.Read(new MemoryStream(bytes), "Rooms");
        Assert.Single(rooms);
        Assert.Equal(["Room ID", "Room Name", "Floor ID"], rooms[0].Take(3));
        Assert.Contains(XlsxReader.Read(new MemoryStream(bytes), "Instructions").SelectMany(r => r), s => s.Contains("NOT deleted"));
        Assert.True(XlsxReader.Read(new MemoryStream(bytes), "Lists").Count > 1);
    }
}

/// <summary>HTTP-level checks of the three features (auth, antiforgery, uploads), sharing one app instance.</summary>
public class FeatureWebTests(AppFactory factory) : IClassFixture<AppFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.SeedAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("/Admin/Rooms/Excel/Export")]
    [InlineData("/Admin/Seats/Excel/Template")]
    [InlineData("/Admin/Backup")]
    [InlineData("/Admin/Backup/Download")]
    [InlineData("/Admin/Rooms/QrCode/1")]
    public async Task Admin_only(string url)
    {
        var anon = await factory.Client().GetAsync(url);
        Assert.NotEqual(HttpStatusCode.OK, anon.StatusCode);
        var staff = await (await Http.SignIn(factory, "staff", AppFactory.StaffPassword)).GetAsync(url);
        Assert.NotEqual(HttpStatusCode.OK, staff.StatusCode);
    }

    [Fact]
    public async Task Uploads_require_antiforgery_token()
    {
        var c = await Http.SignIn(factory, "admin", AppFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.BadRequest, (await Http.PostFile(c, "/Admin/Rooms/Excel/Import", "file", [1], "a.xlsx", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Http.PostFile(c, "/Admin/Backup/Upload", "backup", [1], "a.zip", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Http.PostFile(c, "/Admin/Rooms/QrCode/1/Upload", "image", [1], "a.png", null)).StatusCode);
    }

    [Fact]
    public async Task Excel_round_trip_over_http_preview_then_apply()
    {
        var c = await Http.SignIn(factory, "admin", AppFactory.AdminPassword);
        var export = await c.GetAsync("/Admin/Seats/Excel/Export");
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", export.Content.Headers.ContentType?.MediaType);
        var bytes = await export.Content.ReadAsByteArrayAsync();
        var rows = XlsxReader.Read(new MemoryStream(bytes), "Seats");
        var seatId = int.Parse(rows[1][0]);
        rows[1][1] = "Window seat";
        var s = new XlsxSheet("Seats"); s.Headers.AddRange(rows[0]);
        foreach (var r in rows.Skip(1)) s.Rows.Add(r.Cast<object?>().ToArray());
        var edited = XlsxWriter.Write([s]);

        var token = await Http.TokenFrom(c, "/Admin/Seats/Excel/Import");
        var preview = await Http.PostFile(c, "/Admin/Seats/Excel/Import", "file", edited, "seats.xlsx", token);
        var html = await preview.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Contains("Window seat", html);
        Assert.Contains("Apply import", html);
        using (var scope = factory.Services.CreateScope())
            Assert.NotEqual("Window seat", (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Seats.FindAsync(seatId))!.Name); // preview wrote nothing

        var apply = await Http.PostForm(c, "/Admin/Seats/Excel/Apply", Http.Token(html), new()
        {
            ["token"] = Http.Hidden(html, "token"), ["fingerprint"] = Http.Hidden(html, "fingerprint"), ["fileName"] = "seats.xlsx",
        });
        Assert.Equal(HttpStatusCode.Redirect, apply.StatusCode);
        using (var scope = factory.Services.CreateScope())
            Assert.Equal("Window seat", (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Seats.FindAsync(seatId))!.Name);
        // The staged file is single-use.
        var again = await Http.PostForm(c, "/Admin/Seats/Excel/Apply", Http.Token(html), new()
        {
            ["token"] = Http.Hidden(html, "token"), ["fingerprint"] = Http.Hidden(html, "fingerprint"),
        });
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.EndsWith("/Excel/Import", again.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Branded_qr_upload_is_used_everywhere_and_can_be_reverted()
    {
        var c = await Http.SignIn(factory, "admin", AppFactory.AdminPassword);
        int roomId; string url;
        using (var scope = factory.Services.CreateScope())
        {
            var qr = scope.ServiceProvider.GetRequiredService<BrandedQrService>();
            roomId = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Rooms.OrderByDescending(r => r.Id).FirstAsync()).Id;
            url = (await qr.GetAsync("Rooms", roomId, "http://localhost"))!.OrderUrl;
        }
        var page = await (await c.GetAsync($"/Admin/Rooms/QrCode/{roomId}")).Content.ReadAsStringAsync();
        Assert.Contains(WebUtility.HtmlEncode(url), page);       // the actual ordering link is shown
        Assert.Contains("data-copy=\"#order-url\"", page);        // with a copy action
        var generated = await (await c.GetAsync($"/Admin/Rooms/Qr/{roomId}")).Content.ReadAsByteArrayAsync();

        // An image with a different link is not saved unless acknowledged.
        var wrong = await Http.PostFile(c, $"/Admin/Rooms/QrCode/{roomId}/Upload", "image", QrCodeService.Png("https://example.com/x"), "wrong.png", Http.Token(page));
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        Assert.Contains("Not saved yet", await wrong.Content.ReadAsStringAsync());
        Assert.Equal(generated, await (await c.GetAsync($"/Admin/Rooms/Qr/{roomId}")).Content.ReadAsByteArrayAsync());

        // Rejected type.
        var svg = await Http.PostFile(c, $"/Admin/Rooms/QrCode/{roomId}/Upload", "image", Encoding.UTF8.GetBytes("<svg/>"), "a.svg", Http.Token(page));
        Assert.Equal(HttpStatusCode.Redirect, svg.StatusCode);

        // Matching image (re-encoded with a quiet zone, like a designer's export) is verified and saved.
        var branded = QrCodeService.Png(url);
        var ok = await Http.PostFile(c, $"/Admin/Rooms/QrCode/{roomId}/Upload", "image", branded, "branded.png", Http.Token(page));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.Equal(branded, await (await c.GetAsync($"/Admin/Rooms/Qr/{roomId}")).Content.ReadAsByteArrayAsync());
        Assert.Equal(generated, await (await c.GetAsync($"/Admin/Rooms/Qr/{roomId}?generated=true")).Content.ReadAsByteArrayAsync());
        var sheet = await (await c.GetAsync($"/Admin/Rooms/QrSheet?ids={roomId}")).Content.ReadAsStringAsync();
        Assert.Contains($"/Admin/Rooms/QrImage/{roomId}", sheet);
        page = await (await c.GetAsync($"/Admin/Rooms/QrCode/{roomId}")).Content.ReadAsStringAsync();
        Assert.Contains("Verified", page);
        using (var scope = factory.Services.CreateScope())
        {
            var img = await scope.ServiceProvider.GetRequiredService<AppDbContext>().LocationQrImages.SingleAsync(i => i.RoomId == roomId);
            Assert.Equal((url, url, QrVerification.Matches), (img.DecodedText, img.LinkAtUpload, img.Verification));
        }
        // The ordering link did not change.
        Assert.Contains(WebUtility.HtmlEncode(url), page);

        var revert = await Http.PostForm(c, $"/Admin/Rooms/QrCode/{roomId}/Revert", Http.Token(page), []);
        Assert.Equal(HttpStatusCode.Redirect, revert.StatusCode);
        Assert.Equal(generated, await (await c.GetAsync($"/Admin/Rooms/Qr/{roomId}")).Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Seat_branded_qr_is_separate_from_its_room()
    {
        var c = await Http.SignIn(factory, "admin", AppFactory.AdminPassword);
        int seatId; string url;
        using (var scope = factory.Services.CreateScope())
        {
            seatId = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Seats.OrderBy(s => s.Id).FirstAsync()).Id;
            url = (await scope.ServiceProvider.GetRequiredService<BrandedQrService>().GetAsync("Seats", seatId, "http://localhost"))!.OrderUrl;
        }
        var page = await (await c.GetAsync($"/Admin/Seats/QrCode/{seatId}")).Content.ReadAsStringAsync();
        var png = QrCodeService.Png(url);
        var res = await Http.PostFile(c, $"/Admin/Seats/QrCode/{seatId}/Upload", "image", png, "seat.png", Http.Token(page));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(png, await (await c.GetAsync($"/Admin/Seats/Qr/{seatId}")).Content.ReadAsByteArrayAsync());
        var dl = await c.GetAsync($"/Admin/Seats/QrImage/{seatId}?download=true");
        Assert.Equal($"seat-{seatId}-qr-branded.png", dl.Content.Headers.ContentDisposition?.FileNameStar ?? dl.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
    }
}

/// <summary>Backup and restore; each test gets its own app and database because restores replace everything.</summary>
public class BackupRestoreTests
{
    private static async Task<AppFactory> NewApp()
    {
        var f = new AppFactory();
        await f.SeedAsync();
        return f;
    }

    private static async Task<int> Rooms(AppFactory f)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Rooms.CountAsync();
    }

    private static async Task AddRoom(AppFactory f, string name)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var r = await db.Rooms.FirstAsync();
        db.Rooms.Add(new Room { Name = name, FloorId = r.FloorId, PantryId = r.PantryId, LocationType = LocationType.Desk });
        await db.SaveChangesAsync();
    }

    private static async Task<byte[]> DownloadBackup(HttpClient c)
    {
        var res = await c.GetAsync("/Admin/Backup/Download");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/zip", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadAsByteArrayAsync();
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (n, d) in entries) using (var s = z.CreateEntry(n).Open()) s.Write(d);
        return ms.ToArray();
    }

    private static (byte[] Manifest, byte[] Db) Unzip(byte[] zip)
    {
        using var z = new ZipArchive(new MemoryStream(zip));
        byte[] Read(string n) { using var s = z.GetEntry(n)!.Open(); using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
        return (Read("manifest.json"), Read("pantrygo.db"));
    }

    private static byte[] WithDb(byte[] manifest, byte[] db)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(manifest)!;
        node["databaseSha256"] = Convert.ToHexString(SHA256.HashData(db)).ToLowerInvariant();
        return Zip(("manifest.json", Encoding.UTF8.GetBytes(node.ToJsonString())), ("pantrygo.db", db));
    }

    private static async Task<byte[]> ModifyDb(byte[] db, string sql)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pg-mod-{Guid.NewGuid():N}.db");
        await File.WriteAllBytesAsync(path, db);
        await using (var c = SqliteBackup.Open(path, readOnly: false))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();
        var bytes = await File.ReadAllBytesAsync(path);
        File.Delete(path);
        return bytes;
    }

    private static async Task<RestoreInspection> Inspect(AppFactory f, byte[] zip)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BackupService>().InspectZipAsync(new MemoryStream(zip), "test.zip");
    }

    [Fact]
    public async Task Backup_zip_contains_consistent_database_and_manifest()
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var zip = await DownloadBackup(c);
        using (var z = new ZipArchive(new MemoryStream(zip)))
            Assert.Equal(["manifest.json", "pantrygo.db"], z.Entries.Select(e => e.FullName).Order());
        var (manifest, db) = Unzip(zip);
        var m = JsonSerializer.Deserialize<BackupManifest>(manifest, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
        Assert.Equal("pantrygo-backup", m.Format);
        Assert.False(m.IncludesDataProtectionKeys);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(db)).ToLowerInvariant(), m.DatabaseSha256);
        Assert.Equal(await Rooms(f), m.Counts["Rooms"]);
        Assert.Equal(2, m.Counts["AspNetUsers"]);
        Assert.Contains(m.Migrations, x => x.EndsWith("_BrandedQrImages"));
        var inspection = await Inspect(f, zip);
        Assert.True(inspection.IsValid, string.Join(" ", inspection.Errors));
    }

    [Fact]
    public async Task Restore_over_http_requires_confirmation_and_replaces_data()
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var before = await Rooms(f);
        var zip = await DownloadBackup(c);
        await AddRoom(f, "Added after backup");
        Assert.Equal(before + 1, await Rooms(f));

        var token = await Http.TokenFrom(c, "/Admin/Backup");
        var confirm = await Http.PostFile(c, "/Admin/Backup/Upload", "backup", zip, "b.zip", token);
        var html = await confirm.Content.ReadAsStringAsync();
        Assert.Contains("Confirm restore", html);
        Assert.Contains("restore-compare", html);
        Assert.Equal(before + 1, await Rooms(f)); // validation does not touch the live database

        var stagedToken = Http.Hidden(html, "token");
        var noConfirm = await Http.PostForm(c, "/Admin/Backup/Restore", Http.Token(html), new() { ["token"] = stagedToken, ["confirmText"] = "restore" });
        Assert.Contains("type RESTORE", await noConfirm.Content.ReadAsStringAsync());
        Assert.Equal(before + 1, await Rooms(f));

        var res = await Http.PostForm(c, "/Admin/Backup/Restore", Http.Token(html), new() { ["token"] = stagedToken, ["confirmText"] = "RESTORE", ["understand"] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(before, await Rooms(f));
        // The pre-restore backup exists and contains the room added after the backup (so the restore can be undone).
        var index = await (await c.GetAsync("/Admin/Backup")).Content.ReadAsStringAsync(); // admin still signed in
        Assert.Contains("Restore complete", index);
        var pre = Regex.Match(index, "pre-restore-[0-9-]+\\.db").Value;
        Assert.NotEmpty(pre);
        using var scope = f.Services.CreateScope();
        var undo = await scope.ServiceProvider.GetRequiredService<BackupService>().InspectServerBackupAsync(pre);
        Assert.True(undo.IsValid, string.Join(" ", undo.Errors));
        Assert.Equal(before + 1, undo.BackupCounts["Rooms"]);
        scope.ServiceProvider.GetRequiredService<BackupService>().DeleteStaged(undo.Token);
        // The site works normally afterwards.
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Admin/Rooms")).StatusCode);
    }

    [Fact]
    public async Task Damaged_incompatible_and_unsafe_backups_are_rejected()
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var zip = await DownloadBackup(c);
        var (manifest, db) = Unzip(zip);

        async Task Rejected(byte[] file, string expected)
        {
            var r = await Inspect(f, file);
            Assert.False(r.IsValid);
            Assert.Contains(r.Errors, e => e.Contains(expected, StringComparison.OrdinalIgnoreCase));
        }

        await Rejected(Encoding.UTF8.GetBytes("this is not a zip"), "not a valid ZIP");
        await Rejected(zip[..(zip.Length / 2)], "not a valid ZIP");                                         // truncated download
        await Rejected(Zip(("manifest.json", manifest), ("pantrygo.db", db), ("../evil.txt", [1])), "unexpected entries");
        await Rejected(Zip(("manifest.json", manifest), ("keys/key.xml", [1]), ("pantrygo.db", db)), "unexpected entries");
        await Rejected(Zip(("pantrygo.db", db)), "missing");
        var tampered = (byte[])db.Clone(); tampered[^100] ^= 0xFF;
        await Rejected(Zip(("manifest.json", manifest), ("pantrygo.db", tampered)), "checksum");
        await Rejected(WithDb(manifest, Encoding.UTF8.GetBytes("not sqlite at all, just text padding ..........")), "not a SQLite database");
        var corrupt = (byte[])db.Clone(); for (var i = 4096; i < 4096 * 3 && i < corrupt.Length; i++) corrupt[i] = 0x5A;
        await Rejected(WithDb(manifest, corrupt), "");
        await Rejected(WithDb(manifest, await ModifyDb(db, "INSERT INTO __EFMigrationsHistory VALUES ('29991231000000_FromTheFuture', '99.0');")), "newer version");
        await Rejected(WithDb(manifest, await ModifyDb(db, "DROP TABLE Orders;")), "not a PantryGo database");
        await Rejected(WithDb(manifest, await ModifyDb(db, "PRAGMA foreign_keys=OFF; UPDATE Seats SET RoomId = 999999;")), "broken relationship");
        await Rejected(WithDb(System.Text.Json.Nodes.JsonNode.Parse(manifest)!.AsObject().Also(n => n["format"] = "other").ToJsonString().Bytes(), db), "manifest");

        // Nothing was staged or changed.
        Assert.Equal(await Rooms(f), JsonSerializer.Deserialize<BackupManifest>(manifest, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!.Counts["Rooms"]);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(f.DataDir, "staging"), "restore-*"));

        // Over HTTP the errors are listed and nothing changes.
        var token = await Http.TokenFrom(c, "/Admin/Backup");
        var page = await (await Http.PostFile(c, "/Admin/Backup/Upload", "backup", Zip(("manifest.json", manifest), ("pantrygo.db", tampered)), "bad.zip", token)).Content.ReadAsStringAsync();
        Assert.Contains("restore-errors", page);
        Assert.Contains("Nothing was changed", page);
    }

    [Fact]
    public async Task Oversized_backup_is_rejected_before_unpacking()
    {
        await using var f = await NewApp();
        await using var small = f.WithWebHostBuilder(b => b.UseSetting("PantryGo:MaxBackupUploadMegabytes", "1"));
        using var scope = small.Services.CreateScope();
        var big = Zip(("manifest.json", "{}"u8.ToArray()), ("pantrygo.db", RandomNumberGenerator.GetBytes(1536 * 1024)));
        var r = await scope.ServiceProvider.GetRequiredService<BackupService>().InspectZipAsync(new MemoryStream(big), "big.zip");
        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("1 MB limit"));
    }

    [Fact]
    public async Task Failed_restore_rolls_back_and_site_recovers()
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var zip = await DownloadBackup(c);
        await AddRoom(f, "Must survive a failed restore");
        var expected = await Rooms(f);

        f.Services.GetRequiredService<RestoreHooks>().OnStep = step => step == "after-copy" ? throw new IOException("simulated disk failure") : Task.CompletedTask;
        RestoreResult result;
        using (var scope = f.Services.CreateScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<BackupService>();
            var inspection = await svc.InspectZipAsync(new MemoryStream(zip), "b.zip");
            Assert.True(inspection.IsValid);
            result = await svc.RestoreAsync(inspection.Token!, null, "test");
        }
        f.Services.GetRequiredService<RestoreHooks>().OnStep = null;
        Assert.False(result.Success);
        Assert.Contains("put back exactly as it was", result.Message);
        Assert.True(File.Exists(result.PreRestoreBackup));
        Assert.Equal(expected, await Rooms(f));
        using (var scope = f.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Rooms.AnyAsync(r => r.Name == "Must survive a failed restore"));
        Assert.False(f.Services.GetRequiredService<MaintenanceGate>().IsActive);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Admin/Rooms")).StatusCode);
        Assert.Equal("ok", await SqliteBackup.IntegrityCheckAsync(Path.Combine(f.DataDir, "test.db")));
    }

    [Fact]
    public async Task Requests_get_503_while_a_restore_holds_the_gate()
    {
        await using var f = await NewApp();
        var gate = f.Services.GetRequiredService<MaintenanceGate>();
        Assert.True(gate.TryBegin("someone-else"));
        try
        {
            var res = await f.Client().GetAsync("/");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
            Assert.True(res.Headers.Contains("Retry-After"));
            Assert.False(gate.TryBegin("second"));
        }
        finally { gate.End("someone-else"); }
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, (await f.Client().GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Older_backup_is_upgraded_after_restore()
    {
        await using var f = await NewApp();
        var c = await Http.SignIn(f, "admin", AppFactory.AdminPassword);
        var (manifest, db) = Unzip(await DownloadBackup(c));
        // Simulate a backup taken before the BrandedQrImages migration existed.
        var old = await ModifyDb(db, "DROP TABLE LocationQrImages; DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_BrandedQrImages';");
        using var scope = f.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<BackupService>();
        var inspection = await svc.InspectZipAsync(new MemoryStream(WithDb(manifest, old)), "old.zip");
        Assert.True(inspection.IsValid, string.Join(" ", inspection.Errors));
        Assert.Single(inspection.PendingMigrations);
        var result = await svc.RestoreAsync(inspection.Token!, null, "test");
        Assert.True(result.Success, result.Message);
        using var s2 = f.Services.CreateScope();
        Assert.Equal(0, await s2.ServiceProvider.GetRequiredService<AppDbContext>().LocationQrImages.CountAsync()); // table recreated by migration
    }
}

internal static class TestExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
    public static byte[] Bytes(this string s) => Encoding.UTF8.GetBytes(s);
}

using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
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

    [DbFact]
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

    [DbFact]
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

    [DbFact]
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

    [DbFact]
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

    [DbFact]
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

    [DbFact]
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

    [DbFact]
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

    [DbTheory]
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

    [DbFact]
    public async Task Uploads_require_antiforgery_token()
    {
        var c = await Http.SignIn(factory, "admin", AppFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.BadRequest, (await Http.PostFile(c, "/Admin/Rooms/Excel/Import", "file", [1], "a.xlsx", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Http.PostFile(c, "/Admin/Backup/Upload", "backup", [1], "a.zip", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Http.PostFile(c, "/Admin/Rooms/QrCode/1/Upload", "image", [1], "a.png", null)).StatusCode);
    }

    [DbFact]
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

    [DbFact]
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

    [DbFact]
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

internal static class TestExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
    public static byte[] Bytes(this string s) => Encoding.UTF8.GetBytes(s);
}

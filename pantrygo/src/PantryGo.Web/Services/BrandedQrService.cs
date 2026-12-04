using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PantryGo.Web.Controllers.Admin;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using StbImageSharp;
using ZXing;
using ZXing.Common;

namespace PantryGo.Web.Services;

/// <summary>Result of checking an uploaded branded QR image.</summary>
public sealed record QrInspection(
    string? Error, string? ContentType, int Width, int Height, string? DecodedText, QrVerification Verification)
{
    public bool IsValidImage => Error is null;
}

/// <summary>A room or seat, the ordering link its QR code must carry, and its branded image if one was uploaded.</summary>
public sealed record QrLocation(
    string Kind, int Id, string Title, string Subtitle, string TypeLabel, int RoomId, string OrderUrl,
    LocationQrImage? Image, bool UsesConfiguredHost)
{
    public bool IsSeat => Kind == "Seats";
    public string KindLabel => IsSeat ? "seat" : "room";
    public string BasePath => $"/Admin/{Kind}";
    /// <summary>True when an uploaded image exists but the location's link has changed since it was checked.</summary>
    public bool LinkChangedSinceUpload => Image is not null && Image.LinkAtUpload != OrderUrl;
    /// <summary>The uploaded image is known to carry exactly today's link.</summary>
    public bool ImageMatchesCurrentLink => Image is not null && Image.DecodedText == OrderUrl;
}

/// <summary>
/// Branded QR images: validation (type, size, dimensions, decodable), QR decoding (ZXing.Net) and comparison with the
/// location's ordering link. Images are decoded with a fully managed decoder (StbImageSharp), so no native imaging
/// library is needed on the server.
/// </summary>
public class BrandedQrService(AppDbContext db, LocationService locations, IOptions<PantryGoOptions> options)
{
    public const int MaxDimension = 6000;
    public const int MinDimension = 64;

    public async Task<QrLocation?> GetAsync(string kind, int id, string requestBaseUrl, CancellationToken ct = default)
    {
        var configured = !string.IsNullOrWhiteSpace(options.Value.PublicBaseUrl);
        if (kind == "Rooms")
        {
            var room = await RoomQuery().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (room is null) return null;
            var img = await db.LocationQrImages.AsNoTracking().FirstOrDefaultAsync(i => i.RoomId == id, ct);
            return new QrLocation(kind, id, room.Name, $"{room.Floor!.Building!.Name} · {room.Floor.Name} · {room.Pantry!.Name}",
                room.LocationType.Label(), room.Id, locations.BuildOrderUrl(room, requestBaseUrl), img, configured);
        }
        if (kind == "Seats")
        {
            var seat = await db.Seats.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
            if (seat is null) return null;
            var room = await RoomQuery().FirstAsync(r => r.Id == seat.RoomId, ct);
            var img = await db.LocationQrImages.AsNoTracking().FirstOrDefaultAsync(i => i.SeatId == id, ct);
            return new QrLocation(kind, id, $"Seat {seat.Name}", $"{room.Name} · {room.Floor!.Building!.Name} · {room.Floor.Name}",
                seat.LocationType.Label(), room.Id, locations.BuildOrderUrl(room, requestBaseUrl), img, configured);
        }
        return null;
    }

    private IQueryable<Room> RoomQuery() =>
        db.Rooms.AsNoTracking().Include(r => r.Pantry).Include(r => r.Floor).ThenInclude(f => f!.Building);

    /// <summary>The image that should be shown, printed and downloaded for a location: the branded one if any, else null (use the generated code).</summary>
    public Task<LocationQrImage?> ImageForAsync(string kind, int id, CancellationToken ct = default) =>
        kind == "Seats"
            ? db.LocationQrImages.AsNoTracking().FirstOrDefaultAsync(i => i.SeatId == id, ct)
            : db.LocationQrImages.AsNoTracking().FirstOrDefaultAsync(i => i.RoomId == id, ct);

    public async Task SaveAsync(QrLocation loc, byte[] data, QrInspection check, string? fileName, string? user, DateTime nowUtc, CancellationToken ct = default)
    {
        var img = loc.IsSeat
            ? await db.LocationQrImages.FirstOrDefaultAsync(i => i.SeatId == loc.Id, ct)
            : await db.LocationQrImages.FirstOrDefaultAsync(i => i.RoomId == loc.Id, ct);
        if (img is null)
        {
            img = new LocationQrImage { RoomId = loc.IsSeat ? null : loc.Id, SeatId = loc.IsSeat ? loc.Id : null };
            db.LocationQrImages.Add(img);
        }
        img.Data = data;
        img.ContentType = check.ContentType!;
        img.Width = check.Width;
        img.Height = check.Height;
        img.DecodedText = check.DecodedText;
        img.Verification = check.Verification;
        img.LinkAtUpload = loc.OrderUrl;
        img.OriginalFileName = SafeFileName(fileName);
        img.UploadedAtUtc = nowUtc;
        img.UploadedBy = user;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> RevertAsync(QrLocation loc, CancellationToken ct = default)
    {
        var n = loc.IsSeat
            ? await db.LocationQrImages.Where(i => i.SeatId == loc.Id).ExecuteDeleteAsync(ct)
            : await db.LocationQrImages.Where(i => i.RoomId == loc.Id).ExecuteDeleteAsync(ct);
        return n > 0;
    }

    /// <summary>Validates an upload and decodes its QR code. Never throws for bad input; returns an error instead.</summary>
    public QrInspection Inspect(byte[] data, string expectedUrl, int expectedRoomId)
    {
        var max = options.Value.MaxImageBytes;
        if (data.Length == 0) return Fail("The file is empty.");
        if (data.Length > max) return Fail($"The image must be smaller than {max / 1024 / 1024.0:0.#} MB.");
        var type = ImageSignature.Detect(data);
        if (type is not ("image/png" or "image/jpeg"))
            return Fail("Upload a PNG or JPEG image. (SVG, PDF, WebP and other formats are not accepted.)");

        ImageInfo? info;
        try { using var ms = new MemoryStream(data, writable: false); info = ImageInfo.FromStream(ms); }
        catch (Exception) { info = null; }
        if (info is null) return Fail("The image could not be read; it may be damaged.");
        var (w, h) = (info.Value.Width, info.Value.Height);
        if (w < MinDimension || h < MinDimension) return Fail($"The image is too small ({w}×{h}). Use at least {MinDimension}×{MinDimension} pixels.");
        if (w > MaxDimension || h > MaxDimension) return Fail($"The image is too large ({w}×{h}). Use at most {MaxDimension}×{MaxDimension} pixels.");

        ImageResult pixels;
        try { pixels = ImageResult.FromMemory(data, ColorComponents.RedGreenBlueAlpha); }
        catch (Exception) { return Fail("The image could not be decoded; it may be damaged or use an unsupported variant."); }

        var decoded = Decode(pixels);
        return new QrInspection(null, type, w, h, decoded, Classify(decoded, expectedUrl, expectedRoomId));
    }

    private static QrInspection Fail(string error) => new(error, null, 0, 0, null, QrVerification.Unreadable);

    private static string? Decode(ImageResult img)
    {
        // Flatten transparency onto white: a transparent background otherwise reads as black.
        var rgba = img.Data;
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var a = rgba[i + 3];
            if (a == 255) continue;
            rgba[i] = (byte)((rgba[i] * a + 255 * (255 - a)) / 255);
            rgba[i + 1] = (byte)((rgba[i + 1] * a + 255 * (255 - a)) / 255);
            rgba[i + 2] = (byte)((rgba[i + 2] * a + 255 * (255 - a)) / 255);
            rgba[i + 3] = 255;
        }
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true, TryInverted = true },
        };
        var source = new RGBLuminanceSource(rgba, img.Width, img.Height, RGBLuminanceSource.BitmapFormat.RGBA32);
        return reader.Decode(source)?.Text;
    }

    /// <summary>Compares decoded QR text with the location's link.</summary>
    public static QrVerification Classify(string? decoded, string expectedUrl, int expectedRoomId)
    {
        if (decoded is null) return QrVerification.Unreadable;
        if (decoded == expectedUrl) return QrVerification.Matches;
        if (Uri.TryCreate(decoded, UriKind.Absolute, out var uri)
            && uri.AbsolutePath.EndsWith("/Order/Order-Now", StringComparison.OrdinalIgnoreCase))
        {
            var q = QrPayload.ParseQuery(uri.Query);
            var p = q.TryGetValue("d", out var d) ? QrPayload.Decode(d) ?? q : q;
            if (p.TryGetValue("RoomID", out var rid) && int.TryParse(rid, out var r) && r == expectedRoomId)
                return QrVerification.SameRoomDifferentLink;
        }
        return QrVerification.DifferentLink;
    }

    public static string Explain(QrVerification v, string? decoded) => v switch
    {
        QrVerification.Matches => "Verified: the image's QR code contains exactly this ordering link.",
        QrVerification.SameRoomDifferentLink => "Not an exact match: the QR code opens the ordering page for this room, but the link differs (another host name, or older room/floor/pantry names). Orders will still go to this room, but check that the host is the production address.",
        QrVerification.DifferentLink => $"Mismatch: the QR code contains a different link{(decoded is null ? "" : $" ({Shorten(decoded)})")}. It does not open this location's ordering page directly. If it is a short link or redirect, test it with a phone before printing.",
        _ => "Not verified: no QR code could be read from the image (heavy styling, low contrast, or too small). Test it with a phone before printing.",
    };

    private static string Shorten(string s) => s.Length > 120 ? s[..120] + "…" : s;

    public static string? SafeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = Path.GetFileName(name.Replace('\\', '/'));
        n = new string(n.Where(c => !char.IsControl(c)).ToArray());
        return n.Length > 200 ? n[..200] : n;
    }
}

using Microsoft.AspNetCore.Mvc;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers.Admin;

public sealed class LocationQrViewModel
{
    public required QrLocation Location { get; init; }
    /// <summary>Result of an upload that was checked but not saved (needs acknowledgement).</summary>
    public QrInspection? PendingCheck { get; init; }
}

/// <summary>
/// "QR code &amp; link" page for a room or a seat: shows the ordering link with Copy, the code that is printed
/// (branded image if uploaded, else the generated one), and lets an administrator upload, replace or revert the
/// branded image. Uploading never changes the ordering link.
/// </summary>
[Route("Admin/{kind:regex(^(Rooms|Seats)$)}")]
public class LocationQrController(BrandedQrService qr, TimeProvider clock, Microsoft.Extensions.Options.IOptions<PantryGoOptions> options) : AdminBase
{
    private string BaseUrl() => $"{Request.Scheme}://{Request.Host}{Request.PathBase}";

    [HttpGet("QrCode/{id:int}")]
    public async Task<IActionResult> Index(string kind, int id, CancellationToken ct)
    {
        var loc = await qr.GetAsync(kind, id, BaseUrl(), ct);
        return loc is null ? NotFound() : View("~/Views/LocationQr/Index.cshtml", new LocationQrViewModel { Location = loc });
    }

    [HttpPost("QrCode/{id:int}/Upload")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    public async Task<IActionResult> Upload(string kind, int id, IFormFile? image, bool acknowledge, CancellationToken ct)
    {
        var loc = await qr.GetAsync(kind, id, BaseUrl(), ct);
        if (loc is null) return NotFound();
        if (image is null || image.Length == 0)
        {
            TempData["Error"] = "Choose a PNG or JPEG file to upload.";
            return RedirectToAction(nameof(Index), new { kind, id });
        }
        byte[] data;
        await using (var s = image.OpenReadStream())
        using (var ms = new MemoryStream())
        {
            // Read at most one byte past the limit so an oversized file is rejected without buffering all of it.
            var limit = options.Value.MaxImageBytes;
            var buffer = new byte[81920];
            int read;
            while ((read = await s.ReadAsync(buffer, ct)) > 0 && ms.Length <= limit) ms.Write(buffer, 0, read);
            data = ms.ToArray();
        }
        var check = qr.Inspect(data, loc.OrderUrl, loc.RoomId);
        if (!check.IsValidImage)
        {
            TempData["Error"] = check.Error;
            return RedirectToAction(nameof(Index), new { kind, id });
        }
        if (check.Verification != Domain.QrVerification.Matches && !acknowledge)
        {
            // Not saved: show what was found and ask the administrator to confirm explicitly.
            return View("~/Views/LocationQr/Index.cshtml", new LocationQrViewModel { Location = loc, PendingCheck = check });
        }
        await qr.SaveAsync(loc, data, check, image.FileName, User.Identity?.Name, clock.GetUtcNow().UtcDateTime, ct);
        TempData[check.Verification == Domain.QrVerification.Matches ? "Message" : "Error"] =
            "Branded QR image saved. " + BrandedQrService.Explain(check.Verification, check.DecodedText);
        return RedirectToAction(nameof(Index), new { kind, id });
    }

    [HttpPost("QrCode/{id:int}/Revert")]
    public async Task<IActionResult> Revert(string kind, int id, CancellationToken ct)
    {
        var loc = await qr.GetAsync(kind, id, BaseUrl(), ct);
        if (loc is null) return NotFound();
        TempData["Message"] = await qr.RevertAsync(loc, ct)
            ? "Branded image removed. The system-generated QR code is used again."
            : "There was no branded image; the system-generated QR code is in use.";
        return RedirectToAction(nameof(Index), new { kind, id });
    }

    /// <summary>The uploaded branded image itself (admin only, served from the database).</summary>
    [HttpGet("QrImage/{id:int}")]
    public async Task<IActionResult> Image(string kind, int id, bool download, CancellationToken ct)
    {
        var img = await qr.ImageForAsync(kind, id, ct);
        if (img is null) return NotFound();
        Response.Headers.CacheControl = "private, no-cache";
        var ext = img.ContentType == "image/png" ? "png" : "jpg";
        return download
            ? File(img.Data, img.ContentType, $"{kind.ToLowerInvariant().TrimEnd('s')}-{id}-qr-branded.{ext}")
            : File(img.Data, img.ContentType);
    }
}

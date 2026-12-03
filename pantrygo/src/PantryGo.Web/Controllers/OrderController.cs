using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using PantryGo.Web.Data;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers;

public sealed class OrderNowViewModel
{
    public LocationContext? Location { get; init; }
    public string? D { get; init; }
    public Dictionary<string, string> PlainLocation { get; init; } = [];
    public IReadOnlyList<MenuItemDto> Menu { get; init; } = [];
    public int MaxQuantityPerLine { get; init; }
    public int MaxLines { get; init; }
}

public sealed class ConfirmationViewModel
{
    public required OrderView Order { get; init; }
    public bool CanCancel { get; init; }
    public int CountdownSeconds { get; init; }
    public string? Message { get; init; }
}

/// <summary>Anonymous customer ordering. URLs match the Power Pages site so existing QR codes keep working.</summary>
public class OrderController(
    MenuService menu, LocationService locations, OrderService orders, AppDbContext db, IOptions<PantryGoOptions> options)
    : Controller
{
    [HttpGet("/Order/Order-Now")]
    public async Task<IActionResult> OrderNow(CancellationToken ct)
    {
        var parameters = QrPayload.FromRequestQuery(Request.Query);
        var location = await locations.ResolveAsync(parameters, ct);
        var hasD = Request.Query.ContainsKey("d");
        var vm = new OrderNowViewModel
        {
            Location = location,
            D = hasD ? Request.Query["d"].ToString() : null,
            PlainLocation = hasD ? [] : parameters,
            Menu = location is null ? [] : await menu.GetMenuAsync(ct),
            MaxQuantityPerLine = options.Value.MaxQuantityPerLine,
            MaxLines = options.Value.MaxLinesPerOrder,
        };
        Response.Headers.CacheControl = "no-store";
        return View(vm);
    }

    [HttpPost("/api/public/orders")]
    [EnableRateLimiting("orders")]
    [Consumes("application/json")]
    public async Task<IActionResult> Place([FromBody] PlaceOrderRequest request, CancellationToken ct)
    {
        var result = await orders.PlaceOrderAsync(request, ct);
        if (!result.Success) return BadRequest(new { error = result.Error });
        return Ok(new
        {
            orderId = result.OrderId,
            confirmationUrl = Url.Action(nameof(Confirmation), new { token = result.PublicToken }),
        });
    }

    [HttpGet("/Order/order-confirmation/{token}")]
    public async Task<IActionResult> Confirmation(string token, CancellationToken ct)
    {
        var order = await orders.GetByTokenAsync(token, ct);
        if (order is null) return NotFound();
        Response.Headers.CacheControl = "no-store";
        return View(new ConfirmationViewModel
        {
            Order = order,
            CanCancel = OrderStatusRules.CanCustomerCancel(order.Status),
            CountdownSeconds = options.Value.ConfirmationCountdownSeconds,
            Message = TempData["Message"] as string,
        });
    }

    /// <summary>
    /// Legacy confirmation links used the sequential order number (<c>?OrderID=</c>), which let anyone
    /// view or cancel other people's orders. They are no longer honoured.
    /// </summary>
    [HttpGet("/Order/order-confirmation")]
    public IActionResult LegacyConfirmation() => View("ConfirmationUnavailable");

    [HttpPost("/Order/order-confirmation/{token}/cancel")]
    [EnableRateLimiting("orders")]
    public async Task<IActionResult> Cancel(string token, CancellationToken ct)
    {
        var outcome = await orders.CustomerCancelAsync(token, ct);
        if (outcome == ChangeStatusOutcome.NotFound) return NotFound();
        TempData["Message"] = outcome == ChangeStatusOutcome.Changed
            ? "Your order has been cancelled."
            : "This order can no longer be cancelled because the pantry has already started it.";
        return RedirectToAction(nameof(Confirmation), new { token });
    }

    [HttpGet("/menu-images/{id:int}")]
    [ResponseCache(Duration = 86400, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> Image(int id, CancellationToken ct)
    {
        var image = await db.MenuItemImages.AsNoTracking().FirstOrDefaultAsync(i => i.MenuItemId == id, ct);
        if (image is null) return NotFound();
        var etag = new EntityTagHeaderValue($"\"{image.UpdatedAtUtc.Ticks}\"");
        return File(image.Data, image.ContentType, lastModified: null, entityTag: etag);
    }
}

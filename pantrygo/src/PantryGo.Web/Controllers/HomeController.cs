using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers;

public sealed class HomeViewModel
{
    public IReadOnlyList<Pantry> Pantries { get; init; } = [];
    public Dictionary<OrderStatus, int> TodayByStatus { get; init; } = [];
    public IReadOnlyList<ConsumptionRow> TopItems { get; init; } = [];
}

public class HomeController(AppDbContext db, TimeService time, ReportService reports) : Controller
{
    /// <summary>
    /// Staff landing page. The Power Pages home embedded an external Power BI dashboard (not in the
    /// export); this shows today's order counts and the top items from the native consumption report.
    /// </summary>
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (!(User.IsInRole(Roles.Staff) || User.IsInRole(Roles.Admin))) return View("Welcome");
        var (start, end) = time.UtcRange(time.Today, time.Today);
        var counts = await db.Orders.AsNoTracking()
            .Where(o => o.OrderDateUtc >= start && o.OrderDateUtc < end)
            .GroupBy(o => o.Status).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var top = User.IsInRole(Roles.Admin)
            ? (await reports.ConsumptionAsync(new ConsumptionQuery { From = time.Today.AddDays(-6), To = time.Today }, ct))
                .Where(r => r.TotalQuantity > 0).Take(5).ToList()
            : [];
        return View(new HomeViewModel
        {
            Pantries = await db.Pantries.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Name).ToListAsync(ct),
            TodayByStatus = counts,
            TopItems = top,
        });
    }

    [Route("/Error/{code:int?}")]
    [AllowAnonymous, IgnoreAntiforgeryToken]
    public IActionResult Error(int? code)
    {
        var status = code ?? 500;
        if (HttpContext.Features.Get<IExceptionHandlerPathFeature>() is not null) status = 500;
        Response.StatusCode = status;
        return View("Error", status);
    }
}

[Authorize(Policy = Policies.AdminOnly)]
public class ReportsController(ReportService reports, TimeService time, AppDbContext db) : Controller
{
    public async Task<IActionResult> Consumption(DateOnly? from, DateOnly? to, int? pantryId, bool includeCancelled = false,
        ConsumptionSort sort = ConsumptionSort.MostPopular, string? format = null, CancellationToken ct = default)
    {
        var query = BuildQuery(from, to, pantryId, includeCancelled, sort);
        var rows = await reports.ConsumptionAsync(query, ct);
        if (format == "csv")
        {
            var sb = new StringBuilder("Menu item,Times ordered (quantity),Orders\r\n");
            foreach (var r in rows) sb.Append(Csv(r.MenuItem)).Append(',').Append(r.TotalQuantity).Append(',').Append(r.OrderCount).Append("\r\n");
            return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv",
                $"consumption-{query.From:yyyyMMdd}-{query.To:yyyyMMdd}.csv");
        }
        ViewBag.Pantries = await db.Pantries.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        ViewBag.Query = query;
        return View(rows);
    }

    private ConsumptionQuery BuildQuery(DateOnly? from, DateOnly? to, int? pantryId, bool includeCancelled, ConsumptionSort sort)
    {
        var toDate = to ?? time.Today;
        var fromDate = from ?? toDate.AddDays(-29);
        if (fromDate > toDate) (fromDate, toDate) = (toDate, fromDate);
        return new ConsumptionQuery { From = fromDate, To = toDate, PantryId = pantryId, IncludeCancelled = includeCancelled, Sort = sort };
    }

    /// <summary>Quotes a CSV field and neutralises spreadsheet formula injection.</summary>
    public static string Csv(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}

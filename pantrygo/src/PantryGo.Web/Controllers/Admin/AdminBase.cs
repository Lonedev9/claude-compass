using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Controllers.Admin;

public sealed class PagedList<T>
{
    public required IReadOnlyList<T> Items { get; init; }
    public int Page { get; init; }
    public int TotalPages { get; init; }
    public int TotalCount { get; init; }
    public string? Q { get; init; }
    public string Active { get; init; } = "active";
}

/// <summary>Shared list behaviour for the master-data screens (search, active filter, paging).</summary>
[Authorize(Policy = Policies.AdminOnly)]
public abstract class AdminBase : Controller
{
    protected const int PageSize = 20;

    protected static async Task<PagedList<T>> PageAsync<T>(IQueryable<T> query, int page, string? q, string active, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        page = Math.Clamp(page, 1, pages);
        var items = await query.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(ct);
        return new PagedList<T> { Items = items, Page = page, TotalPages = pages, TotalCount = total, Q = q, Active = active };
    }

    /// <summary>"active" (default, like the source "Active ..." views), "inactive" or "all".</summary>
    protected static string NormalizeActive(string? active) => active is "all" or "inactive" ? active : "active";

    protected static string Like(string q) => "%" + q.Trim().Replace("%", "").Replace("_", "") + "%";

    protected void Saved(string what) => TempData["Message"] = $"{what} saved.";
}

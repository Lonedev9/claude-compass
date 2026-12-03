using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;
using PantryGo.Web.Services;

namespace PantryGo.Web.Controllers.Admin;

[Route("Admin/MenuCategories/[action]/{id?}")]
public class MenuCategoriesController(AppDbContext db) : AdminBase
{
    [HttpGet("/Admin/MenuCategories")]
    public async Task<IActionResult> Index(string? q, string? active, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.MenuCategories.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)));
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public IActionResult Create() => View("Edit", new MenuCategory());

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,IsActive")] MenuCategory model)
    {
        if (!ModelState.IsValid) return View("Edit", model);
        db.MenuCategories.Add(model);
        await db.SaveChangesAsync();
        Saved("Menu category");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id) => await db.MenuCategories.FindAsync(id) is { } e ? View(e) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,IsActive")] MenuCategory model)
    {
        var e = await db.MenuCategories.FindAsync(id);
        if (e is null) return NotFound();
        if (!ModelState.IsValid) { model.Id = id; return View(model); }
        e.Name = model.Name.Trim(); e.IsActive = model.IsActive;
        await db.SaveChangesAsync();
        Saved("Menu category");
        return RedirectToAction(nameof(Index));
    }
}

[Route("Admin/MenuItems/[action]/{id?}")]
public class MenuItemsController(AppDbContext db, IOptions<PantryGoOptions> options) : AdminBase
{
    [HttpGet("/Admin/MenuItems")]
    public async Task<IActionResult> Index(string? q, string? active, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.MenuItems.AsNoTracking().Include(x => x.MenuCategory).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)) || EF.Functions.Like(x.MenuCategory!.Name, Like(q)));
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        ViewBag.WithImage = (await db.MenuItemImages.AsNoTracking().Select(i => i.MenuItemId).ToListAsync(ct)).ToHashSet();
        return View(await PageAsync(query.OrderBy(x => x.MenuCategory!.Name).ThenBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public async Task<IActionResult> Create() { await Lists(); return View("Edit", new MenuItem()); }

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,MenuCategoryId,Description,IsActive")] MenuItem model, IFormFile? image)
    {
        await Validate(model);
        var upload = await ReadImage(image);
        if (!ModelState.IsValid) { await Lists(); return View("Edit", model); }
        if (upload is not null) model.Image = upload;
        db.MenuItems.Add(model);
        await db.SaveChangesAsync();
        Saved("Menu item");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var e = await db.MenuItems.Include(x => x.ModifierGroups).ThenInclude(l => l.ModifierGroup).FirstOrDefaultAsync(x => x.Id == id);
        if (e is null) return NotFound();
        ViewBag.HasImage = await db.MenuItemImages.AnyAsync(i => i.MenuItemId == id);
        await Lists();
        return View(e);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,MenuCategoryId,Description,IsActive")] MenuItem model, IFormFile? image, bool removeImage = false)
    {
        var e = await db.MenuItems.Include(x => x.Image).FirstOrDefaultAsync(x => x.Id == id);
        if (e is null) return NotFound();
        await Validate(model);
        var upload = await ReadImage(image);
        if (!ModelState.IsValid)
        {
            model.Id = id;
            ViewBag.HasImage = e.Image is not null;
            await Lists();
            return View(model);
        }
        e.Name = model.Name.Trim(); e.MenuCategoryId = model.MenuCategoryId; e.Description = model.Description?.Trim(); e.IsActive = model.IsActive;
        if (upload is not null)
        {
            if (e.Image is null) e.Image = upload;
            else { e.Image.Data = upload.Data; e.Image.ContentType = upload.ContentType; e.Image.UpdatedAtUtc = upload.UpdatedAtUtc; }
        }
        else if (removeImage && e.Image is not null)
        {
            db.MenuItemImages.Remove(e.Image);
        }
        await db.SaveChangesAsync();
        Saved("Menu item");
        return RedirectToAction(nameof(Index));
    }

    private async Task Validate(MenuItem m)
    {
        if (!await db.MenuCategories.AnyAsync(c => c.Id == m.MenuCategoryId)) ModelState.AddModelError(nameof(m.MenuCategoryId), "Choose a menu category.");
    }

    /// <summary>Accepts JPEG, PNG, GIF or WebP, identified by file signature (not by the client-supplied type).</summary>
    private async Task<MenuItemImage?> ReadImage(IFormFile? file)
    {
        if (file is null || file.Length == 0) return null;
        if (file.Length > options.Value.MaxImageBytes)
        {
            ModelState.AddModelError("image", $"The image must be smaller than {options.Value.MaxImageBytes / 1024 / 1024} MB.");
            return null;
        }
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        var bytes = ms.ToArray();
        var type = ImageSignature.Detect(bytes);
        if (type is null)
        {
            ModelState.AddModelError("image", "Upload a JPEG, PNG, GIF or WebP image.");
            return null;
        }
        return new MenuItemImage { Data = bytes, ContentType = type, UpdatedAtUtc = DateTime.UtcNow };
    }

    private async Task Lists() =>
        ViewBag.Categories = new SelectList(await db.MenuCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(), "Id", "Name");
}

public static class ImageSignature
{
    public static string? Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (b.Length >= 6 && (b[..6].SequenceEqual("GIF87a"u8) || b[..6].SequenceEqual("GIF89a"u8))) return "image/gif";
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}

[Route("Admin/ModifierGroups/[action]/{id?}")]
public class ModifierGroupsController(AppDbContext db) : AdminBase
{
    [HttpGet("/Admin/ModifierGroups")]
    public async Task<IActionResult> Index(string? q, string? active, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.ModifierGroups.AsNoTracking().Include(g => g.Modifiers).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)));
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public IActionResult Create() => View("Edit", new ModifierGroup());

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,IsRequired,SelectionType,Description,IsActive")] ModifierGroup model)
    {
        Validate(model);
        if (!ModelState.IsValid) return View("Edit", model);
        db.ModifierGroups.Add(model);
        await db.SaveChangesAsync();
        Saved("Modifier group");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id) =>
        await db.ModifierGroups.Include(g => g.Modifiers).FirstOrDefaultAsync(g => g.Id == id) is { } e ? View(e) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,IsRequired,SelectionType,Description,IsActive")] ModifierGroup model)
    {
        var e = await db.ModifierGroups.FindAsync(id);
        if (e is null) return NotFound();
        Validate(model);
        if (!ModelState.IsValid) { model.Id = id; return View(model); }
        e.Name = model.Name.Trim(); e.IsRequired = model.IsRequired; e.SelectionType = model.SelectionType;
        e.Description = model.Description?.Trim(); e.IsActive = model.IsActive;
        await db.SaveChangesAsync();
        Saved("Modifier group");
        return RedirectToAction(nameof(Index));
    }

    private void Validate(ModifierGroup m)
    {
        if (!Enum.IsDefined(m.SelectionType)) ModelState.AddModelError(nameof(m.SelectionType), "Invalid selection type.");
    }
}

[Route("Admin/Modifiers/[action]/{id?}")]
public class ModifiersController(AppDbContext db) : AdminBase
{
    [HttpGet("/Admin/Modifiers")]
    public async Task<IActionResult> Index(string? q, string? active, int? groupId, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.Modifiers.AsNoTracking().Include(x => x.ModifierGroup).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.Name, Like(q)) || EF.Functions.Like(x.ModifierGroup!.Name, Like(q)));
        if (groupId is not null) query = query.Where(x => x.ModifierGroupId == groupId);
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.ModifierGroup!.Name).ThenBy(x => x.Name), page, q, active, ct));
    }

    [HttpGet] public async Task<IActionResult> Create(int? groupId) { await Lists(); return View("Edit", new Modifier { ModifierGroupId = groupId ?? 0 }); }

    [HttpPost]
    public async Task<IActionResult> Create([Bind("Name,ModifierGroupId,Description,IsActive")] Modifier model)
    {
        await Validate(model);
        if (!ModelState.IsValid) { await Lists(); return View("Edit", model); }
        db.Modifiers.Add(model);
        await db.SaveChangesAsync();
        Saved("Modifier");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var e = await db.Modifiers.FindAsync(id);
        if (e is null) return NotFound();
        await Lists();
        return View(e);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("Name,ModifierGroupId,Description,IsActive")] Modifier model)
    {
        var e = await db.Modifiers.FindAsync(id);
        if (e is null) return NotFound();
        await Validate(model);
        if (!ModelState.IsValid) { model.Id = id; await Lists(); return View(model); }
        e.Name = model.Name.Trim(); e.ModifierGroupId = model.ModifierGroupId; e.Description = model.Description?.Trim(); e.IsActive = model.IsActive;
        await db.SaveChangesAsync();
        Saved("Modifier");
        return RedirectToAction(nameof(Index));
    }

    private async Task Validate(Modifier m)
    {
        if (!await db.ModifierGroups.AnyAsync(g => g.Id == m.ModifierGroupId)) ModelState.AddModelError(nameof(m.ModifierGroupId), "Choose a modifier group.");
    }

    private async Task Lists() =>
        ViewBag.Groups = new SelectList(await db.ModifierGroups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(), "Id", "Name");
}

[Route("Admin/MenuItemModifierGroups/[action]/{id?}")]
public class MenuItemModifierGroupsController(AppDbContext db) : AdminBase
{
    [HttpGet("/Admin/MenuItemModifierGroups")]
    public async Task<IActionResult> Index(string? q, string? active, int? menuItemId, int page = 1, CancellationToken ct = default)
    {
        active = NormalizeActive(active);
        var query = db.MenuItemModifierGroups.AsNoTracking().Include(x => x.MenuItem).Include(x => x.ModifierGroup).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => EF.Functions.Like(x.MenuItem!.Name, Like(q)) || EF.Functions.Like(x.ModifierGroup!.Name, Like(q)));
        if (menuItemId is not null) query = query.Where(x => x.MenuItemId == menuItemId);
        if (active != "all") query = query.Where(x => x.IsActive == (active == "active"));
        return View(await PageAsync(query.OrderBy(x => x.MenuItem!.Name).ThenBy(x => x.DisplayOrder ?? 99), page, q, active, ct));
    }

    [HttpGet]
    public async Task<IActionResult> Create(int? menuItemId)
    {
        await Lists();
        return View("Edit", new MenuItemModifierGroup { MenuItemId = menuItemId ?? 0 });
    }

    [HttpPost]
    public async Task<IActionResult> Create([Bind("MenuItemId,ModifierGroupId,DisplayOrder,IsActive")] MenuItemModifierGroup model)
    {
        await Validate(model, null);
        if (!ModelState.IsValid) { await Lists(); return View("Edit", model); }
        db.MenuItemModifierGroups.Add(model);
        await db.SaveChangesAsync();
        Saved("Menu item modifier group");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var e = await db.MenuItemModifierGroups.FindAsync(id);
        if (e is null) return NotFound();
        await Lists();
        return View(e);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, [Bind("MenuItemId,ModifierGroupId,DisplayOrder,IsActive")] MenuItemModifierGroup model)
    {
        var e = await db.MenuItemModifierGroups.FindAsync(id);
        if (e is null) return NotFound();
        await Validate(model, id);
        if (!ModelState.IsValid) { model.Id = id; await Lists(); return View(model); }
        e.MenuItemId = model.MenuItemId; e.ModifierGroupId = model.ModifierGroupId; e.DisplayOrder = model.DisplayOrder; e.IsActive = model.IsActive;
        await db.SaveChangesAsync();
        Saved("Menu item modifier group");
        return RedirectToAction(nameof(Index));
    }

    private async Task Validate(MenuItemModifierGroup m, int? id)
    {
        if (!await db.MenuItems.AnyAsync(x => x.Id == m.MenuItemId)) ModelState.AddModelError(nameof(m.MenuItemId), "Choose a menu item.");
        if (!await db.ModifierGroups.AnyAsync(x => x.Id == m.ModifierGroupId)) ModelState.AddModelError(nameof(m.ModifierGroupId), "Choose a modifier group.");
        if (await db.MenuItemModifierGroups.AnyAsync(x => x.MenuItemId == m.MenuItemId && x.ModifierGroupId == m.ModifierGroupId && x.Id != id))
            ModelState.AddModelError("", "This modifier group is already linked to this menu item.");
    }

    private async Task Lists()
    {
        ViewBag.MenuItems = new SelectList(await db.MenuItems.AsNoTracking().OrderBy(x => x.Name).ToListAsync(), "Id", "Name");
        ViewBag.Groups = new SelectList(await db.ModifierGroups.AsNoTracking().OrderBy(x => x.Name).ToListAsync(), "Id", "Name");
        ViewBag.DisplayOrders = new SelectList(
            new[] { 1, 2, 3, 4 }.Select(i => new { Value = i, Text = EnumLabels.DisplayOrderLabel(i) }), "Value", "Text");
    }
}

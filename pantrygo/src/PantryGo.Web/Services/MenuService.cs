using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Services;

public sealed record ModifierDto(int Id, string Name);

public sealed record ModifierGroupDto(
    int Id, string Name, bool IsRequired, SelectionType SelectionType, int? DisplayOrder,
    IReadOnlyList<ModifierDto> Modifiers);

public sealed record MenuItemDto(
    int Id, string Name, string? Description, int CategoryId, string CategoryName,
    long? ImageVersion, IReadOnlyList<ModifierGroupDto> Groups);

public class MenuService(AppDbContext db)
{
    /// <summary>
    /// The customer menu. Mirrors the Order-Now FetchXML: active items, linked through active
    /// MenuItem-ModifierGroup rows to active modifiers (groups without active modifiers drop out,
    /// as with the source's inner join). In addition, inactive modifier groups and items in an
    /// inactive category are hidden, and groups are ordered by Display Order.
    /// </summary>
    public async Task<IReadOnlyList<MenuItemDto>> GetMenuAsync(CancellationToken ct = default)
    {
        var items = await db.MenuItems.AsNoTracking()
            .Where(i => i.IsActive && i.MenuCategory!.IsActive)
            .OrderBy(i => i.MenuCategory!.Name).ThenBy(i => i.Name)
            .Select(i => new
            {
                i.Id, i.Name, i.Description, i.MenuCategoryId, Category = i.MenuCategory!.Name,
                ImageTicks = i.Image != null ? (long?)i.Image.UpdatedAtUtc.Ticks : null,
            })
            .ToListAsync(ct);

        var links = await db.MenuItemModifierGroups.AsNoTracking()
            .Where(l => l.IsActive && l.ModifierGroup!.IsActive && l.MenuItem!.IsActive)
            .Select(l => new
            {
                l.MenuItemId, l.DisplayOrder, GroupId = l.ModifierGroupId, GroupName = l.ModifierGroup!.Name,
                l.ModifierGroup.IsRequired, l.ModifierGroup.SelectionType,
            })
            .ToListAsync(ct);

        var groupIds = links.Select(l => l.GroupId).Distinct().ToList();
        var modifiers = await db.Modifiers.AsNoTracking()
            .Where(m => m.IsActive && groupIds.Contains(m.ModifierGroupId))
            .OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.Name, m.ModifierGroupId })
            .ToListAsync(ct);
        var modsByGroup = modifiers.GroupBy(m => m.ModifierGroupId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ModifierDto>)g.Select(m => new ModifierDto(m.Id, m.Name)).ToList());

        var linksByItem = links.GroupBy(l => l.MenuItemId).ToDictionary(g => g.Key, g => g.ToList());

        return items.Select(i =>
        {
            var groups = linksByItem.TryGetValue(i.Id, out var ls)
                ? ls.Where(l => modsByGroup.ContainsKey(l.GroupId))
                    .OrderBy(l => l.DisplayOrder ?? int.MaxValue).ThenBy(l => l.GroupName, StringComparer.OrdinalIgnoreCase)
                    .Select(l => new ModifierGroupDto(l.GroupId, l.GroupName, l.IsRequired, l.SelectionType, l.DisplayOrder, modsByGroup[l.GroupId]))
                    .ToList()
                : [];
            return new MenuItemDto(i.Id, i.Name, i.Description, i.MenuCategoryId, i.Category, i.ImageTicks, groups);
        }).ToList();
    }
}

public sealed record ValidatedModifier(int ModifierId, string Name, int GroupId, int? DisplayOrder);

public static class ModifierRules
{
    public const string SweetenerGroup = "sweetener";
    public const string SweetenerLevelGroup = "sweetener level";
    public const string NoSugar = "no sugar";
    public const string None = "none";

    private static string Norm(string s) => s.Trim().ToLowerInvariant();

    /// <summary>
    /// Validates the modifiers chosen for one cart line.
    /// Rules: every modifier must belong to one of the item's groups; a Single group allows at most
    /// one choice; a required group needs at least one; plus the source's Sweetener rule:
    /// "No Sugar" ⇒ Sweetener Level must be "None", any other sweetener ⇒ "None" is not allowed.
    /// </summary>
    public static (IReadOnlyList<ValidatedModifier> Modifiers, string? Error) Validate(
        MenuItemDto item, IReadOnlyCollection<int> selectedModifierIds)
    {
        if (selectedModifierIds.Count != selectedModifierIds.Distinct().Count())
            return ([], $"Duplicate option selected for {item.Name}.");

        var byModifier = item.Groups
            .SelectMany(g => g.Modifiers.Select(m => (Group: g, Modifier: m)))
            .ToDictionary(x => x.Modifier.Id);

        var chosen = new List<ValidatedModifier>();
        foreach (var id in selectedModifierIds)
        {
            if (!byModifier.TryGetValue(id, out var hit))
                return ([], $"An option selected for {item.Name} is no longer available. Please re-add the item.");
            chosen.Add(new ValidatedModifier(hit.Modifier.Id, hit.Modifier.Name, hit.Group.Id, hit.Group.DisplayOrder));
        }

        foreach (var group in item.Groups)
        {
            var count = chosen.Count(c => c.GroupId == group.Id);
            if (group.SelectionType == SelectionType.Single && count > 1)
                return ([], $"Choose only one option for {group.Name}.");
            if (group.IsRequired && count == 0)
                return ([], $"Please choose {group.Name} for {item.Name}.");
        }

        var sweetenerError = CheckSweetener(item, chosen);
        if (sweetenerError is not null) return ([], sweetenerError);

        return (chosen
            .OrderBy(c => c.DisplayOrder ?? int.MaxValue)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList(), null);
    }

    private static string? CheckSweetener(MenuItemDto item, List<ValidatedModifier> chosen)
    {
        var sweetener = item.Groups.FirstOrDefault(g => Norm(g.Name) == SweetenerGroup);
        var level = item.Groups.FirstOrDefault(g => Norm(g.Name) == SweetenerLevelGroup);
        if (sweetener is null || level is null) return null;

        var sweetenerChoices = chosen.Where(c => c.GroupId == sweetener.Id).ToList();
        var levelChoices = chosen.Where(c => c.GroupId == level.Id).ToList();
        var noSugar = sweetenerChoices.Any(c => Norm(c.Name) == NoSugar);
        var levelHasNoneOption = level.Modifiers.Any(m => Norm(m.Name) == None);

        if (noSugar)
        {
            if (levelHasNoneOption && (levelChoices.Count != 1 || Norm(levelChoices[0].Name) != None))
                return $"With \"No Sugar\", {level.Name} must be \"None\".";
        }
        else if (levelChoices.Any(c => Norm(c.Name) == None))
        {
            return $"\"None\" is only available for {level.Name} when \"No Sugar\" is chosen.";
        }
        return null;
    }
}

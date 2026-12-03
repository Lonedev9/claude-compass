using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Data;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Infrastructure;

/// <summary>Sample data for local testing only (invoked explicitly with <c>seed-demo --yes</c>).</summary>
public static class DemoData
{
    public static async Task<bool> SeedAsync(AppDbContext db)
    {
        if (await db.Buildings.AnyAsync() || await db.MenuItems.AnyAsync()) return false;

        var building = new Building { Name = "Demo Tower" };
        var floor = new Floor { Name = "Level 3", Building = building };
        var pantryNorth = new Pantry { Name = "Pantry 3N", Floor = floor, Side = PantrySide.North };
        var pantrySouth = new Pantry { Name = "Pantry 3S", Floor = floor, Side = PantrySide.South };
        var rooms = new[]
        {
            new Room { Name = "Open Office A", Floor = floor, Pantry = pantryNorth, LocationType = LocationType.Desk, SeatNumberAllocated = true },
            new Room { Name = "Meeting Room 301", Floor = floor, Pantry = pantryNorth, LocationType = LocationType.MeetingRoom },
            new Room { Name = "Reception", Floor = floor, Pantry = pantrySouth, LocationType = LocationType.Reception },
        };
        db.AddRange(rooms);
        db.Add(new Seat { Name = "A-01", Room = rooms[0], LocationType = LocationType.Desk });

        var hot = new MenuCategory { Name = "Hot Drinks" };
        var cold = new MenuCategory { Name = "Cold Drinks" };

        var sweetener = new ModifierGroup { Name = "Sweetener", IsRequired = true, SelectionType = SelectionType.Single };
        sweetener.Modifiers.AddRange([new Modifier { Name = "Sugar" }, new Modifier { Name = "Honey" }, new Modifier { Name = "Sweetener" }, new Modifier { Name = "No Sugar" }]);
        var level = new ModifierGroup { Name = "Sweetener Level", IsRequired = true, SelectionType = SelectionType.Single };
        level.Modifiers.AddRange([new Modifier { Name = "None" }, new Modifier { Name = "Low" }, new Modifier { Name = "Medium" }, new Modifier { Name = "High" }]);
        var milk = new ModifierGroup { Name = "Milk", IsRequired = true, SelectionType = SelectionType.Single };
        milk.Modifiers.AddRange([new Modifier { Name = "No Milk" }, new Modifier { Name = "Full Fat" }, new Modifier { Name = "Skimmed" }, new Modifier { Name = "Oat" }]);
        var ice = new ModifierGroup { Name = "Ice", IsRequired = true, SelectionType = SelectionType.Single };
        ice.Modifiers.AddRange([new Modifier { Name = "With Ice" }, new Modifier { Name = "No Ice" }]);

        var tea = new MenuItem { Name = "Karak Tea", MenuCategory = hot, Description = "Spiced milk tea" };
        var coffee = new MenuItem { Name = "Americano", MenuCategory = hot, Description = "Double shot" };
        var water = new MenuItem { Name = "Still Water", MenuCategory = cold };
        var juice = new MenuItem { Name = "Orange Juice", MenuCategory = cold, Description = "Freshly squeezed" };
        db.AddRange(tea, coffee, water, juice);
        db.AddRange(
            new MenuItemModifierGroup { MenuItem = tea, ModifierGroup = sweetener, DisplayOrder = 1 },
            new MenuItemModifierGroup { MenuItem = tea, ModifierGroup = level, DisplayOrder = 2 },
            new MenuItemModifierGroup { MenuItem = coffee, ModifierGroup = milk, DisplayOrder = 1 },
            new MenuItemModifierGroup { MenuItem = coffee, ModifierGroup = sweetener, DisplayOrder = 2 },
            new MenuItemModifierGroup { MenuItem = coffee, ModifierGroup = level, DisplayOrder = 3 },
            new MenuItemModifierGroup { MenuItem = juice, ModifierGroup = ice, DisplayOrder = 1 });

        await db.SaveChangesAsync();
        return true;
    }
}

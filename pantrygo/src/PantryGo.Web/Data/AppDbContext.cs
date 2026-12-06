using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Data;

public class ApplicationUser : IdentityUser
{
    public string? DisplayName { get; set; }
    /// <summary>Set when an administrator creates or resets the account; forces a password change at next sign-in.</summary>
    public bool MustChangePassword { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>Supplies the name stamped into audit columns.</summary>
public interface ICurrentUserAccessor
{
    string? UserName { get; }
}

public sealed class HttpCurrentUserAccessor(IHttpContextAccessor accessor) : ICurrentUserAccessor
{
    public string? UserName => accessor.HttpContext?.User?.Identity?.IsAuthenticated == true
        ? accessor.HttpContext.User.Identity!.Name
        : null;
}

public class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUserAccessor? currentUser = null)
    : IdentityDbContext<ApplicationUser>(options), IDataProtectionKeyContext
{
    /// <summary>
    /// Explicit case-insensitive, accent-sensitive collation for every name and order-snapshot text column, so searching
    /// and sorting behave the same whatever the hosted database's default collation is (it may be case-sensitive).
    /// </summary>
    public const string TextCollation = "Latin1_General_100_CI_AS";

    /// <summary>ASP.NET Core Data Protection keys (sign-in cookies, form tokens) when stored in the database.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<Building> Buildings => Set<Building>();
    public DbSet<Floor> Floors => Set<Floor>();
    public DbSet<Pantry> Pantries => Set<Pantry>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<Seat> Seats => Set<Seat>();
    public DbSet<MenuCategory> MenuCategories => Set<MenuCategory>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<MenuItemImage> MenuItemImages => Set<MenuItemImage>();
    public DbSet<ModifierGroup> ModifierGroups => Set<ModifierGroup>();
    public DbSet<Modifier> Modifiers => Set<Modifier>();
    public DbSet<MenuItemModifierGroup> MenuItemModifierGroups => Set<MenuItemModifierGroup>();
    public DbSet<LocationQrImage> LocationQrImages => Set<LocationQrImage>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OrderItemModifier> OrderItemModifiers => Set<OrderItemModifier>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        // Master data is never hard-deleted through the UI (the source lists had no Delete action);
        // Restrict prevents accidental orphaning if someone deletes rows directly.
        b.Entity<Floor>().HasOne(x => x.Building).WithMany(x => x.Floors)
            .HasForeignKey(x => x.BuildingId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Pantry>().HasOne(x => x.Floor).WithMany()
            .HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Room>().HasOne(x => x.Floor).WithMany()
            .HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Room>().HasOne(x => x.Pantry).WithMany()
            .HasForeignKey(x => x.PantryId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Seat>().HasOne(x => x.Room).WithMany()
            .HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MenuItem>().HasOne(x => x.MenuCategory).WithMany()
            .HasForeignKey(x => x.MenuCategoryId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MenuItem>().HasOne(x => x.Image).WithOne()
            .HasForeignKey<MenuItemImage>(x => x.MenuItemId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<MenuItemImage>().HasKey(x => x.MenuItemId);
        b.Entity<Modifier>().HasOne(x => x.ModifierGroup).WithMany(x => x.Modifiers)
            .HasForeignKey(x => x.ModifierGroupId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MenuItemModifierGroup>().HasOne(x => x.MenuItem).WithMany(x => x.ModifierGroups)
            .HasForeignKey(x => x.MenuItemId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MenuItemModifierGroup>().HasOne(x => x.ModifierGroup).WithMany()
            .HasForeignKey(x => x.ModifierGroupId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MenuItemModifierGroup>().HasIndex(x => new { x.MenuItemId, x.ModifierGroupId }).IsUnique();

        b.Entity<LocationQrImage>().HasOne(x => x.Room).WithMany()
            .HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<LocationQrImage>().HasOne(x => x.Seat).WithMany()
            .HasForeignKey(x => x.SeatId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<LocationQrImage>().HasIndex(x => x.RoomId).IsUnique().HasFilter("[RoomId] IS NOT NULL");
        b.Entity<LocationQrImage>().HasIndex(x => x.SeatId).IsUnique().HasFilter("[SeatId] IS NOT NULL");
        b.Entity<LocationQrImage>().Property(x => x.Verification).HasConversion<int>();
        b.Entity<LocationQrImage>().ToTable(t => t.HasCheckConstraint("CK_LocationQrImage_OneLocation",
            "([RoomId] IS NOT NULL AND [SeatId] IS NULL) OR ([RoomId] IS NULL AND [SeatId] IS NOT NULL)"));

        b.Entity<Order>().HasIndex(x => x.PublicToken).IsUnique();
        b.Entity<Order>().HasIndex(x => new { x.PantryId, x.OrderDateUtc });
        b.Entity<Order>().HasIndex(x => x.OrderDateUtc);
        b.Entity<Order>().Property(x => x.Status).HasConversion<int>();
        b.Entity<OrderItem>().HasOne(x => x.Order).WithMany(x => x.Items)
            .HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<OrderItemModifier>().HasOne(x => x.OrderItem).WithMany(x => x.Modifiers)
            .HasForeignKey(x => x.OrderItemId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<OrderItem>().HasIndex(x => x.MenuItemId);

        // Case-insensitive searching and sorting (EF.Functions.Like, OrderBy) independent of the database default collation.
        foreach (var type in new[] { typeof(Building), typeof(Floor), typeof(Pantry), typeof(Room), typeof(Seat),
                     typeof(MenuCategory), typeof(MenuItem), typeof(ModifierGroup), typeof(Modifier) })
        {
            b.Entity(type).Property("Name").UseCollation(TextCollation);
        }
        foreach (var p in new[] { "Building", "Floor", "Pantry", "Room", "Seat", "LocationType" })
            b.Entity<Order>().Property(p).UseCollation(TextCollation);
        b.Entity<OrderItem>().Property(x => x.MenuItemName).UseCollation(TextCollation);
        b.Entity<OrderItemModifier>().Property(x => x.ModifierName).UseCollation(TextCollation);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampAudit();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampAudit();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampAudit()
    {
        var now = DateTime.UtcNow;
        var user = currentUser?.UserName;
        foreach (var entry in ChangeTracker.Entries<AuditableEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.CreatedAtUtc == default) entry.Entity.CreatedAtUtc = now;
                entry.Entity.CreatedBy ??= user;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.ModifiedAtUtc = now;
                // Outside a web request (CLI import) keep a ModifiedBy the caller set explicitly.
                if (user is not null || !entry.Property(e => e.ModifiedBy).IsModified) entry.Entity.ModifiedBy = user;
            }
        }
    }
}

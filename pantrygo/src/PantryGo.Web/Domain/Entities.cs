using System.ComponentModel.DataAnnotations;

namespace PantryGo.Web.Domain;

/// <summary>Common audit columns (the Power Pages lists showed Created By / Modified By).</summary>
public abstract class AuditableEntity
{
    public DateTime CreatedAtUtc { get; set; }
    [MaxLength(256)] public string? CreatedBy { get; set; }
    public DateTime? ModifiedAtUtc { get; set; }
    [MaxLength(256)] public string? ModifiedBy { get; set; }
}

/// <summary>
/// Integer primary keys deliberately mirror the Dataverse auto-number IDs
/// (cr844_*_id). Preserving them during data migration keeps already-printed
/// QR codes (which carry RoomID / PantryID) working.
/// </summary>
public class Building : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public List<Floor> Floors { get; set; } = [];
}

public class Floor : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public int BuildingId { get; set; }
    public Building? Building { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Pantry : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public int FloorId { get; set; }
    public Floor? Floor { get; set; }
    public PantrySide? Side { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Set by Pantry Config when a tablet is paired with this pantry.</summary>
    public bool IsDeviceActive { get; set; }
}

public class Room : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public int FloorId { get; set; }
    public Floor? Floor { get; set; }
    public int PantryId { get; set; }
    public Pantry? Pantry { get; set; }
    public LocationType LocationType { get; set; } = LocationType.Desk;
    /// <summary>When true, the customer must type a seat number (1-999) to order.</summary>
    public bool SeatNumberAllocated { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Seat : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public int RoomId { get; set; }
    public Room? Room { get; set; }
    public LocationType LocationType { get; set; } = LocationType.Desk;
    public bool IsActive { get; set; } = true;
}

public class MenuCategory : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class MenuItem : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public int MenuCategoryId { get; set; }
    public MenuCategory? MenuCategory { get; set; }
    [MaxLength(100)] public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public MenuItemImage? Image { get; set; }
    public List<MenuItemModifierGroup> ModifierGroups { get; set; } = [];
}

/// <summary>Replaces the Dataverse note (annotation) attachment used as the item photo.</summary>
public class MenuItemImage
{
    public int MenuItemId { get; set; }
    [Required, MaxLength(100)] public string ContentType { get; set; } = "";
    [Required] public byte[] Data { get; set; } = [];
    public DateTime UpdatedAtUtc { get; set; }
}

public class ModifierGroup : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public bool IsRequired { get; set; } = true;
    public SelectionType SelectionType { get; set; } = SelectionType.Single;
    [MaxLength(100)] public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public List<Modifier> Modifiers { get; set; } = [];
}

public class Modifier : AuditableEntity
{
    public int Id { get; set; }
    [Required, MaxLength(850)] public string Name { get; set; } = "";
    public int ModifierGroupId { get; set; }
    public ModifierGroup? ModifierGroup { get; set; }
    [MaxLength(100)] public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Links a menu item to a modifier group (cr844_menuitemmodifiergroup).</summary>
public class MenuItemModifierGroup : AuditableEntity
{
    public int Id { get; set; }
    public int MenuItemId { get; set; }
    public MenuItem? MenuItem { get; set; }
    public int ModifierGroupId { get; set; }
    public ModifierGroup? ModifierGroup { get; set; }
    /// <summary>1 = First … 4 = Fourth (Dataverse choice). Null sorts last.</summary>
    [Range(1, 4)] public int? DisplayOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Order
{
    /// <summary>The order number shown to customers and staff ("Order #12345").</summary>
    public int Id { get; set; }
    /// <summary>Unguessable token used in the customer confirmation URL.</summary>
    [Required, MaxLength(64)] public string PublicToken { get; set; } = "";
    public DateTime OrderDateUtc { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.New;

    // Location snapshot, denormalised exactly as cr844_ordermaster stores it.
    [MaxLength(850)] public string? Building { get; set; }
    public int? BuildingId { get; set; }
    [MaxLength(850)] public string? Floor { get; set; }
    public int? FloorId { get; set; }
    [MaxLength(850)] public string? Pantry { get; set; }
    public int? PantryId { get; set; }
    [MaxLength(850)] public string? Room { get; set; }
    public int? RoomId { get; set; }
    [MaxLength(100)] public string? Seat { get; set; }
    [MaxLength(100)] public string? LocationType { get; set; }
    public int? LocationTypeId { get; set; }

    public DateTime? StatusChangedAtUtc { get; set; }
    [MaxLength(256)] public string? StatusChangedBy { get; set; }
    public bool CancelledByCustomer { get; set; }

    public List<OrderItem> Items { get; set; } = [];
}

public class OrderItem
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public int MenuItemId { get; set; }
    [Required, MaxLength(850)] public string MenuItemName { get; set; } = "";
    public int Quantity { get; set; }
    public List<OrderItemModifier> Modifiers { get; set; } = [];
}

public class OrderItemModifier
{
    public int Id { get; set; }
    public int OrderItemId { get; set; }
    public OrderItem? OrderItem { get; set; }
    public int ModifierId { get; set; }
    [Required, MaxLength(850)] public string ModifierName { get; set; } = "";
    public int? ModifierGroupId { get; set; }
    /// <summary>Snapshot of the group's display order for this item, used to sort modifiers on the dashboard.</summary>
    public int? DisplayOrder { get; set; }
}

/// <summary>
/// A marketing-designed ("branded") QR image uploaded for one room or one seat. Stored in the database
/// (so it is part of every backup), never on disk. The ordering link itself is not stored here as the
/// source of truth: it is always rebuilt from the location, and <see cref="LinkAtUpload"/> records what it
/// was when the image was checked, so a later host/name change can be flagged.
/// </summary>
public class LocationQrImage
{
    public int Id { get; set; }
    public int? RoomId { get; set; }
    public Room? Room { get; set; }
    public int? SeatId { get; set; }
    public Seat? Seat { get; set; }
    [Required, MaxLength(100)] public string ContentType { get; set; } = "";
    [Required] public byte[] Data { get; set; } = [];
    public int Width { get; set; }
    public int Height { get; set; }
    [MaxLength(260)] public string? OriginalFileName { get; set; }
    /// <summary>Text decoded from the image's QR code, or null when no code could be read.</summary>
    [MaxLength(4000)] public string? DecodedText { get; set; }
    [Required, MaxLength(4000)] public string LinkAtUpload { get; set; } = "";
    public QrVerification Verification { get; set; }
    public DateTime UploadedAtUtc { get; set; }
    [MaxLength(256)] public string? UploadedBy { get; set; }
}

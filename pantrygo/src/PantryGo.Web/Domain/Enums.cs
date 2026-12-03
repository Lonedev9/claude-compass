namespace PantryGo.Web.Domain;

/// <summary>Order status codes exactly as stored in cr844_orderstatus.</summary>
public enum OrderStatus
{
    New = 1,
    InProgress = 2,
    Completed = 3,
    Cancelled = 4,
}

/// <summary>cr844_room / cr844_seat "Location Type" choice values.</summary>
public enum LocationType
{
    Desk = 1,
    Lobby = 2,
    MeetingRoom = 3,
    Reception = 4,
    Office = 5,
}

/// <summary>cr844_pantry "Side" choice values.</summary>
public enum PantrySide
{
    North = 1,
    South = 2,
    East = 3,
    West = 4,
}

/// <summary>cr844_modifiergroup "Selection Type" choice values.</summary>
public enum SelectionType
{
    Single = 1,
    Multiple = 2,
}

public static class EnumLabels
{
    public static string Label(this OrderStatus s) => s switch
    {
        OrderStatus.New => "New",
        OrderStatus.InProgress => "In Progress",
        OrderStatus.Completed => "Completed",
        OrderStatus.Cancelled => "Cancelled",
        _ => s.ToString(),
    };

    public static string Label(this LocationType t) => t switch
    {
        LocationType.Desk => "Desk",
        LocationType.Lobby => "Lobby",
        LocationType.MeetingRoom => "Meeting Room",
        LocationType.Reception => "Reception",
        LocationType.Office => "Office",
        _ => t.ToString(),
    };

    public static string Label(this PantrySide s) => s.ToString();

    public static string Label(this SelectionType s) => s.ToString();

    public static string DisplayOrderLabel(int? order) => order switch
    {
        1 => "First",
        2 => "Second",
        3 => "Third",
        4 => "Fourth",
        _ => "—",
    };
}

public static class Roles
{
    public const string Admin = "Admin";
    public const string Staff = "Staff";
    public static readonly string[] All = [Admin, Staff];
}

public static class Policies
{
    public const string StaffOrAdmin = "StaffOrAdmin";
    public const string AdminOnly = "AdminOnly";
}

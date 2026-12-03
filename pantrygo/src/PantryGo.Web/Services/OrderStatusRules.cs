using PantryGo.Web.Domain;

namespace PantryGo.Web.Services;

/// <summary>
/// Status transitions from the Operator Dashboard v6 NEXT_STEPS map:
/// New → In Progress | Cancelled; In Progress → Completed | Cancelled; Completed and Cancelled are final.
/// Customers may cancel only while the order is New (Order Confirmation v2.7).
/// </summary>
public static class OrderStatusRules
{
    private static readonly Dictionary<OrderStatus, OrderStatus[]> Next = new()
    {
        [OrderStatus.New] = [OrderStatus.InProgress, OrderStatus.Cancelled],
        [OrderStatus.InProgress] = [OrderStatus.Completed, OrderStatus.Cancelled],
        [OrderStatus.Completed] = [],
        [OrderStatus.Cancelled] = [],
    };

    public static IReadOnlyList<OrderStatus> AllowedNext(OrderStatus current) =>
        Next.TryGetValue(current, out var next) ? next : [];

    public static bool CanStaffChange(OrderStatus from, OrderStatus to) => AllowedNext(from).Contains(to);

    public static bool IsFinal(OrderStatus status) => AllowedNext(status).Count == 0;

    public static bool CanCustomerCancel(OrderStatus current) => current == OrderStatus.New;
}

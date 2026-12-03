using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PantryGo.Web.Domain;

namespace PantryGo.Web.Services;

/// <summary>Real-time order notification service (BRD). Implemented with SignalR.</summary>
public interface IOrderNotifier
{
    Task OrderChangedAsync(int? pantryId, int orderId, string kind);
}

/// <summary>
/// Staff fulfilment devices join a group per pantry and receive "orderChanged" pushes.
/// Only signed-in Staff/Admin users can connect.
/// </summary>
[Authorize(Policy = Policies.StaffOrAdmin)]
public class OrdersHub : Hub
{
    public static string GroupFor(int pantryId) => "pantry-" + pantryId;

    public Task JoinPantry(int pantryId) => Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(pantryId));

    public Task LeavePantry(int pantryId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(pantryId));
}

public class SignalROrderNotifier(IHubContext<OrdersHub> hub) : IOrderNotifier
{
    public Task OrderChangedAsync(int? pantryId, int orderId, string kind) =>
        pantryId is null
            ? Task.CompletedTask
            : hub.Clients.Group(OrdersHub.GroupFor(pantryId.Value)).SendAsync("orderChanged", new { orderId, kind });
}

using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class PublicMenuHub : Hub
{
    public static string RestaurantMenuGroup(Guid restaurantId)
    {
        return $"restaurant-menu:{restaurantId:N}";
    }

    public Task JoinRestaurantMenu(Guid restaurantId)
    {
        if (restaurantId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return Groups.AddToGroupAsync(Context.ConnectionId, RestaurantMenuGroup(restaurantId), Context.ConnectionAborted);
    }

    public Task LeaveRestaurantMenu(Guid restaurantId)
    {
        if (restaurantId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return Groups.RemoveFromGroupAsync(Context.ConnectionId, RestaurantMenuGroup(restaurantId));
    }
}

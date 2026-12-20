using Backend.Contracts.Identity;
using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class NotificationHub(
    UserGrpc.UserGrpcClient usersClient,
    ILogger<NotificationHub> logger) : Hub
{
    public static string UserGroup(Guid userId)
    {
        return $"user:{userId:N}";
    }

    public const string PlatformAdminGroup = "platform-admin";

    public const string RestaurantAdminGroup = "restaurant-admin";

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

    public override async Task OnConnectedAsync()
    {
        var user = await RealtimeAuthHelper.GetActiveUserAsync(usersClient, Context, logger);
        if (user is null || !Guid.TryParse(user.UserId, out var userId) || userId == Guid.Empty)
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId), Context.ConnectionAborted);
        if (string.Equals(user.RoleId, "platform_admin", StringComparison.OrdinalIgnoreCase))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, PlatformAdminGroup, Context.ConnectionAborted);
        }
        else if (string.Equals(user.RoleId, "admin", StringComparison.OrdinalIgnoreCase))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, RestaurantAdminGroup, Context.ConnectionAborted);
        }

        await base.OnConnectedAsync();
    }
}

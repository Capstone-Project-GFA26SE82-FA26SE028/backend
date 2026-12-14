using Backend.Contracts.Identity;
using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class RestaurantStaffHub(
    UserGrpc.UserGrpcClient usersClient,
    ILogger<RestaurantStaffHub> logger) : Hub
{
    public static string RestaurantGroup(Guid restaurantId)
    {
        return $"restaurant:{restaurantId:N}";
    }

    public override async Task OnConnectedAsync()
    {
        var user = await RealtimeAuthHelper.GetActiveUserAsync(usersClient, Context, logger);
        if (user is null
            || !Guid.TryParse(user.RestaurantId, out var restaurantId)
            || restaurantId == Guid.Empty)
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, RestaurantGroup(restaurantId), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}

using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class TableSessionHub(
    GuestAccessGrpc.GuestAccessGrpcClient guestAccessClient,
    RestaurantAccessGrpc.RestaurantAccessGrpcClient? restaurantAccessClient = null) : Hub
{
    public static string GroupName(Guid sessionId)
    {
        return $"table-session:{sessionId:N}";
    }

    public static string RestaurantMenuGroup(Guid restaurantId)
    {
        return $"restaurant-menu:{restaurantId:N}";
    }

    public async Task JoinTableSession(Guid sessionId)
    {
        if (sessionId == Guid.Empty)
        {
            throw new HubException("Phiên bàn không hợp lệ.");
        }

        var httpContext = Context.GetHttpContext();
        var token = httpContext?.Request.Cookies[$"guest_access_{sessionId:N}"] ?? string.Empty;
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new HubException("Thiếu quyền truy cập phiên bàn.");
        }

        try
        {
            await guestAccessClient.GetMeAsync(
                new GuestAccessRequest
                {
                    TableSessionId = sessionId.ToString(),
                    Token = token
                },
                deadline: DateTime.UtcNow.AddSeconds(5),
                cancellationToken: Context.ConnectionAborted);
        }
        catch (RpcException ex)
        {
            throw new HubException(ex.Status.Detail);
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(sessionId), Context.ConnectionAborted);

        if (restaurantAccessClient is null)
        {
            return;
        }

        try
        {
            var scope = await restaurantAccessClient.ResolveDataScopeAsync(
                new RestaurantDataScopeRequest
                {
                    TableSessionId = sessionId.ToString(),
                    GuestToken = token,
                    AllowCustomer = true
                },
                deadline: DateTime.UtcNow.AddSeconds(5),
                cancellationToken: Context.ConnectionAborted);
            if (Guid.TryParse(scope.RestaurantId, out var restaurantId) && restaurantId != Guid.Empty)
            {
                var menuGroup = RestaurantMenuGroup(restaurantId);
                Context.Items[MenuGroupItemKey(sessionId)] = menuGroup;
                await Groups.AddToGroupAsync(Context.ConnectionId, menuGroup, Context.ConnectionAborted);
            }
        }
        catch (RpcException)
        {
        }
    }

    public async Task LeaveTableSession(Guid sessionId)
    {
        if (sessionId == Guid.Empty)
        {
            return;
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(sessionId));
        if (Context.Items.Remove(MenuGroupItemKey(sessionId), out var groupObj) && groupObj is string menuGroup)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, menuGroup);
        }
    }

    private static string MenuGroupItemKey(Guid sessionId)
    {
        return $"menu-group:{sessionId:N}";
    }
}

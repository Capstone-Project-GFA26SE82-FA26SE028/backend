using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class MenuRealtimePublisher(
    IHubContext<RestaurantStaffHub> staffHubContext,
    IHubContext<TableSessionHub> tableSessionHubContext,
    IHubContext<NotificationHub> notificationHubContext,
    ILogger<MenuRealtimePublisher> logger,
    IHubContext<PublicMenuHub>? publicMenuHubContext = null) : IMenuRealtimePublisher
{
    public async Task PublishMenuUpdatedAsync(MenuRealtimeEvent payload, CancellationToken ct)
    {
        if (payload.RestaurantId == Guid.Empty)
        {
            return;
        }

        var tasks = new List<Task>(4)
        {
            SendAsync(staffHubContext.Clients.Group(RestaurantStaffHub.RestaurantGroup(payload.RestaurantId)), "staff", payload, ct),
            SendAsync(tableSessionHubContext.Clients.Group(TableSessionHub.RestaurantMenuGroup(payload.RestaurantId)), "table-session", payload, ct),
            SendAsync(notificationHubContext.Clients.Group(NotificationHub.RestaurantMenuGroup(payload.RestaurantId)), "notification", payload, ct)
        };
        if (publicMenuHubContext is not null)
        {
            tasks.Add(SendAsync(publicMenuHubContext.Clients.Group(PublicMenuHub.RestaurantMenuGroup(payload.RestaurantId)), "public-menu", payload, ct));
        }

        await Task.WhenAll(tasks);
    }

    private async Task SendAsync(IClientProxy clients, string channel, MenuRealtimeEvent payload, CancellationToken ct)
    {
        try
        {
            await clients.SendAsync("MenuUpdated", payload, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to publish MenuUpdated ({Action}) on {Channel} hub for restaurant {RestaurantId}.",
                payload.Action,
                channel,
                payload.RestaurantId);
        }
    }
}

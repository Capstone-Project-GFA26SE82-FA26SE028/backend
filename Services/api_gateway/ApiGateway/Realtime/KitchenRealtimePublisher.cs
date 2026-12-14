using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class KitchenRealtimePublisher(
    IHubContext<RestaurantStaffHub> hubContext,
    ILogger<KitchenRealtimePublisher> logger) : IKitchenRealtimePublisher
{
    public async Task PublishKitchenUpdatedAsync(KitchenRealtimeEvent payload, CancellationToken ct)
    {
        if (payload.RestaurantId == Guid.Empty)
        {
            return;
        }

        try
        {
            await hubContext.Clients
                .Group(RestaurantStaffHub.RestaurantGroup(payload.RestaurantId))
                .SendAsync("KitchenUpdated", payload, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to publish KitchenUpdated for restaurant {RestaurantId}.",
                payload.RestaurantId);
        }
    }
}

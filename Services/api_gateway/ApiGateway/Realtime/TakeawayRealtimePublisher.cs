using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class TakeawayRealtimePublisher(
    IHubContext<NotificationHub> hubContext,
    ILogger<TakeawayRealtimePublisher> logger) : ITakeawayRealtimePublisher
{
    public async Task PublishOrderUpdatedAsync(TakeawayOrderRealtimeEvent payload, CancellationToken ct)
    {
        if (payload.CustomerUserId == Guid.Empty || payload.OrderId == Guid.Empty)
        {
            return;
        }

        try
        {
            await hubContext.Clients
                .Group(NotificationHub.UserGroup(payload.CustomerUserId))
                .SendAsync("TakeawayOrderUpdated", payload, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to publish TakeawayOrderUpdated for customer {CustomerUserId} and order {OrderId}.",
                payload.CustomerUserId,
                payload.OrderId);
        }
    }
}

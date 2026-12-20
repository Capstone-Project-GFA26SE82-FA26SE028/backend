using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class PlatformRealtimePublisher(
    IHubContext<NotificationHub> hubContext,
    ILogger<PlatformRealtimePublisher> logger) : IPlatformRealtimePublisher
{
    public async Task PublishPlatformUpdatedAsync(PlatformRealtimeEvent payload, CancellationToken ct)
    {
        try
        {
            await hubContext.Clients
                .Group(NotificationHub.PlatformAdminGroup)
                .SendAsync("PlatformUpdated", payload, ct);

            if (string.Equals(payload.Scope, "roles", StringComparison.OrdinalIgnoreCase))
            {
                await hubContext.Clients
                    .Group(NotificationHub.RestaurantAdminGroup)
                    .SendAsync("RolesUpdated", payload, ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to publish PlatformUpdated ({Scope}/{Action}).",
                payload.Scope,
                payload.Action);
        }
    }
}

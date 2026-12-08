using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class RestaurantStaffRealtimePublisher(
    IHubContext<RestaurantStaffHub> hubContext,
    ILogger<RestaurantStaffRealtimePublisher> logger) : IRestaurantStaffRealtimePublisher
{
    public Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
    {
        return PublishGroupEventAsync("WaiterUpdated", payload, ct);
    }

    public Task PublishCashierUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
    {
        return PublishGroupEventAsync("CashierUpdated", payload, ct);
    }

    public Task PublishCashierCommittedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
    {
        return hubContext.Clients.Group(RestaurantStaffHub.RestaurantGroup(payload.RestaurantId))
            .SendAsync("CashierUpdated", payload, ct);
    }

    public Task PublishInventoryUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
    {
        return PublishGroupEventAsync("InventoryUpdated", payload, ct);
    }

    private async Task PublishGroupEventAsync(string eventName, RestaurantStaffRealtimeEvent payload, CancellationToken ct)
    {
        if (payload.RestaurantId == Guid.Empty)
        {
            return;
        }

        try
        {
            await hubContext.Clients
                .Group(RestaurantStaffHub.RestaurantGroup(payload.RestaurantId))
                .SendAsync(eventName, payload, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to publish {EventName} ({Scope}/{Action}) for restaurant {RestaurantId}.",
                eventName,
                payload.Scope,
                payload.Action,
                payload.RestaurantId);
        }
    }
}

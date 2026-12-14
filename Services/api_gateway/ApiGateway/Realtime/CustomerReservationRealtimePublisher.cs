using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class CustomerReservationRealtimePublisher(
    IHubContext<NotificationHub> hubContext,
    ILogger<CustomerReservationRealtimePublisher> logger) : ICustomerReservationRealtimePublisher
{
    public async Task PublishReservationUpdatedAsync(CustomerReservationRealtimeEvent payload, CancellationToken ct)
    {
        if (payload.CustomerUserId == Guid.Empty || payload.ReservationId == Guid.Empty)
        {
            return;
        }

        try
        {
            await hubContext.Clients
                .Group(NotificationHub.UserGroup(payload.CustomerUserId))
                .SendAsync("ReservationUpdated", payload, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to publish ReservationUpdated ({Action}) for customer {CustomerUserId} and reservation {ReservationId}.",
                payload.Action,
                payload.CustomerUserId,
                payload.ReservationId);
        }
    }
}

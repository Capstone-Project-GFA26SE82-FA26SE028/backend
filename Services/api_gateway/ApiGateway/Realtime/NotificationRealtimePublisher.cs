using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class NotificationRealtimePublisher(
    IHubContext<NotificationHub> hubContext,
    ILogger<NotificationRealtimePublisher> logger) : INotificationRealtimePublisher
{
    public async Task DispatchAsync(NotificationDispatchRequest payload, CancellationToken ct)
    {
        var groups = payload.RecipientUserIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Select(NotificationHub.UserGroup)
            .ToList();

        if (groups.Count == 0)
        {
            return;
        }

        var message = new NotificationRealtimeEvent
        {
            NotificationId = payload.NotificationId,
            RestaurantId = payload.RestaurantId,
            Type = payload.Type,
            Title = payload.Title,
            Message = payload.Message,
            EntityType = payload.EntityType,
            EntityId = payload.EntityId,
            CreatedAt = payload.CreatedAt
        };

        try
        {
            await hubContext.Clients
                .Groups(groups)
                .SendAsync("NotificationReceived", message, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to dispatch realtime notification {NotificationId}.",
                payload.NotificationId);
        }
    }
}

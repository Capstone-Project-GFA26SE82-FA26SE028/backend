using System.Net.Http.Json;
using Identity.BLL.Interfaces;
using Shared.Common.Messaging;

namespace Identity.API.Clients;

public sealed class GatewayNotificationRealtimeDispatcher(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<GatewayNotificationRealtimeDispatcher> logger,
    IMessageBrokerPublisher? messageBroker = null) : INotificationRealtimeDispatcher
{
    public async Task DispatchAsync(NotificationRealtimeDispatch notification, CancellationToken ct)
    {
        if (notification.RecipientUserIds.Count == 0)
        {
            return;
        }

        if (messageBroker is { IsEnabled: true })
        {
            var published = await messageBroker.TryPublishAsync(
                RabbitMqRoutingKeys.RealtimeNotification,
                new NotificationDispatchMessage
                {
                    NotificationId = notification.NotificationId,
                    RestaurantId = notification.RestaurantId,
                    Type = notification.Type,
                    Title = notification.Title,
                    Message = notification.Message,
                    EntityType = notification.EntityType,
                    EntityId = notification.EntityId,
                    CreatedAt = notification.CreatedAt,
                    RecipientUserIds = notification.RecipientUserIds.ToList()
                },
                notification.NotificationId,
                ct);
            if (published)
            {
                return;
            }
        }

        var gatewayUrl = configuration["Notifications:GatewayUrl"]?.TrimEnd('/');
        var serviceKey = configuration["Notifications:ServiceKey"];
        if (string.IsNullOrWhiteSpace(gatewayUrl) || string.IsNullOrWhiteSpace(serviceKey) || serviceKey.Length < 32)
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{gatewayUrl}/api/internal/notifications/dispatch");
            request.Headers.Add("x-notification-key", serviceKey);
            request.Content = JsonContent.Create(notification);

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Gateway notification dispatch returned HTTP {StatusCode} for {NotificationId}.",
                    (int)response.StatusCode,
                    notification.NotificationId);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to dispatch realtime notification {NotificationId} to gateway.",
                notification.NotificationId);
        }
    }
}

using System.Net.Http.Json;
using Identity.BLL.Interfaces;

namespace Identity.API.Clients;

public sealed class GatewayNotificationRealtimeDispatcher(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<GatewayNotificationRealtimeDispatcher> logger) : INotificationRealtimeDispatcher
{
    public async Task DispatchAsync(NotificationRealtimeDispatch notification, CancellationToken ct)
    {
        if (notification.RecipientUserIds.Count == 0)
        {
            return;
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

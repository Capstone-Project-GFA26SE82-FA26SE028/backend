using System.Net.Http.Json;
using Restaurant.BLL.Interfaces;
using Restaurant.Common.DTOs;
using Shared.Common.Messaging;

namespace Restaurant.API.Reservations;

public sealed class GatewayReservationRealtimeDispatcher(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<GatewayReservationRealtimeDispatcher> logger,
    IMessageBrokerPublisher? messageBroker = null) : IReservationExpirationRealtimeDispatcher
{
    public async Task DispatchAsync(IReadOnlyList<ReservationExpirationEvent> events, CancellationToken ct)
    {
        if (events.Count == 0)
        {
            return;
        }

        if (messageBroker is { IsEnabled: true })
        {
            var payload = events.Select(item => new ReservationRealtimeMessage
            {
                ReservationId = item.ReservationId,
                RestaurantId = item.RestaurantId,
                RestaurantName = item.RestaurantName,
                CustomerUserRef = item.CustomerUserRef,
                Action = item.Action,
                Status = item.Status,
                TableSessionId = item.TableSessionId
            }).ToList();

            var published = await messageBroker.TryPublishAsync(
                RabbitMqRoutingKeys.RealtimeReservation,
                payload,
                ct: ct);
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
                $"{gatewayUrl}/api/internal/reservations/realtime");
            request.Headers.Add("x-notification-key", serviceKey);
            request.Content = JsonContent.Create(events);

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Gateway reservation realtime dispatch returned HTTP {StatusCode} for {Count} events.",
                    (int)response.StatusCode,
                    events.Count);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to dispatch {Count} reservation expiration realtime events to gateway.",
                events.Count);
        }
    }
}

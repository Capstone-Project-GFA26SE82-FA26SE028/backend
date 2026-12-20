using System.Net.Http.Json;
using Identity.BLL.Interfaces;
using Shared.Common.Messaging;

namespace Identity.API.Clients;

public sealed class GatewayIdentityRealtimeDispatcher(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<GatewayIdentityRealtimeDispatcher> logger,
    IMessageBrokerPublisher? messageBroker = null) : IIdentityRealtimeDispatcher
{
    public async Task DispatchAsync(IdentityRealtimeDispatch payload, CancellationToken ct)
    {
        if (messageBroker is { IsEnabled: true })
        {
            var published = await messageBroker.TryPublishAsync(
                RabbitMqRoutingKeys.RealtimeIdentity,
                new IdentityRealtimeMessage
                {
                    Scope = payload.Scope,
                    Action = payload.Action,
                    UserId = payload.UserId,
                    RestaurantId = payload.RestaurantId,
                    SourceRestaurantId = payload.SourceRestaurantId,
                    TargetRestaurantId = payload.TargetRestaurantId
                },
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
                $"{gatewayUrl}/api/internal/identity/realtime");
            request.Headers.Add("x-notification-key", serviceKey);
            request.Content = JsonContent.Create(payload);

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Gateway identity realtime dispatch returned HTTP {StatusCode} for {Scope}/{Action}.",
                    (int)response.StatusCode,
                    payload.Scope,
                    payload.Action);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to dispatch identity realtime {Scope}/{Action} to gateway.",
                payload.Scope,
                payload.Action);
        }
    }
}

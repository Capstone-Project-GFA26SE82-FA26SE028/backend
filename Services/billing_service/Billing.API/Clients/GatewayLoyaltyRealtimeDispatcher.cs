using System.Net.Http.Json;
using Billing.BLL.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Shared.Common.Messaging;

namespace Billing.API.Clients;

public sealed class GatewayLoyaltyRealtimeDispatcher(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<GatewayLoyaltyRealtimeDispatcher> logger,
    IMessageBrokerPublisher? messageBroker = null) : ILoyaltyRealtimeDispatcher
{
    public async Task DispatchPointsSettledAsync(Guid restaurantId, Guid customerId, Guid billId, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty || billId == Guid.Empty)
        {
            return;
        }

        if (messageBroker is { IsEnabled: true })
        {
            var published = await messageBroker.TryPublishAsync(
                RabbitMqRoutingKeys.RealtimeLoyalty,
                new LoyaltyRealtimeMessage
                {
                    RestaurantId = restaurantId,
                    CustomerId = customerId,
                    BillId = billId,
                    Action = "points_settled"
                },
                billId,
                ct);
            if (published)
            {
                return;
            }
        }

        var key = configuration["Notifications:ServiceKey"];
        var gateway = configuration["Notifications:GatewayUrl"]?.TrimEnd('/');
        if (string.IsNullOrEmpty(key)
            || key.Length < 32
            || !Uri.TryCreate(gateway, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, gateway + "/api/internal/loyalty/realtime");
            request.Headers.Add("x-notification-key", key);
            request.Content = JsonContent.Create(new
            {
                RestaurantId = restaurantId,
                CustomerId = customerId,
                BillId = billId,
                Action = "points_settled"
            });
            using var client = httpClientFactory.CreateClient("CashierRealtime");
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Chưa phát được realtime loyalty cho bill {BillId}: {ErrorType}.",
                billId,
                ex.GetType().Name);
        }
    }
}

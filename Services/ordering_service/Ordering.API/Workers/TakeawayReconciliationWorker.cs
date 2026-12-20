using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Ordering.BLL.Interfaces;
using Ordering.Common.DTOs;
using Ordering.DAL.Models;
using Shared.Common.Messaging;
using Shared.Persistence.RestaurantIsolation;

namespace Ordering.API.Workers;

public sealed class TakeawayReconciliationWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<TakeawayReconciliationWorker> logger,
    IMessageBrokerPublisher? messageBroker = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var updates = new List<TakeawayRealtimeUpdateDTO>();
                updates.AddRange(await ReconcilePaymentsAsync(stoppingToken));
                updates.AddRange(await ReconcileDeliveriesAsync(stoppingToken));

                if (updates.Count > 0)
                {
                    await PublishRealtimeAsync(updates, stoppingToken);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Takeaway reconciliation will retry.");
            }
        }
    }

    private async Task<List<TakeawayRealtimeUpdateDTO>> ReconcilePaymentsAsync(CancellationToken ct)
    {
        using var discovery = scopes.CreateScope();
        var db = discovery.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var restaurantIds = await db.Orders.IgnoreQueryFilters()
            .Where(order => order.RestaurantRef.HasValue && order.CustomerUserRef.HasValue
                && (order.Status == "PendingPayment" || order.CancellationRequested))
            .Select(order => order.RestaurantRef!.Value)
            .Distinct()
            .ToListAsync(ct);

        var updates = new List<TakeawayRealtimeUpdateDTO>();
        foreach (var restaurantId in restaurantIds)
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<RestaurantDataScope>().Select(restaurantId);
            updates.AddRange(await scope.ServiceProvider.GetRequiredService<IOrderService>().ReconcileTakeawayWithUpdates(ct));
        }

        return updates;
    }

    private async Task<List<TakeawayRealtimeUpdateDTO>> ReconcileDeliveriesAsync(CancellationToken ct)
    {
        using var discovery = scopes.CreateScope();
        var lalamove = discovery.ServiceProvider.GetService<ILalamoveClient>();
        if (lalamove is null || !lalamove.IsConfigured)
        {
            return [];
        }

        var staleBefore = DateTime.UtcNow.AddSeconds(-30);
        var db = discovery.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var restaurantIds = await db.Orders.IgnoreQueryFilters()
            .Where(order => order.RestaurantRef.HasValue
                && order.CustomerUserRef.HasValue
                && order.Channel == "Takeaway"
                && order.FulfillmentType == "Delivery"
                && order.Status != "Cancelled"
                && order.Status != "Rejected"
                && order.Status != "Completed"
                && order.OrderDelivery != null
                && order.OrderDelivery.Provider == "Lalamove"
                && order.OrderDelivery.ExternalOrderId != null
                && order.OrderDelivery.ExternalOrderId != ""
                && order.OrderDelivery.UpdatedAt <= staleBefore
                && ((order.OrderDelivery.Status != "COMPLETED"
                        && order.OrderDelivery.Status != "CANCELED"
                        && order.OrderDelivery.Status != "EXPIRED"
                        && order.OrderDelivery.Status != "REJECTED")
                    || (order.OrderDelivery.Status == "COMPLETED" && order.Status == "ReadyForPickup")))
            .Select(order => order.RestaurantRef!.Value)
            .Distinct()
            .ToListAsync(ct);

        var updates = new List<TakeawayRealtimeUpdateDTO>();
        foreach (var restaurantId in restaurantIds)
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<RestaurantDataScope>().Select(restaurantId);
            updates.AddRange(await scope.ServiceProvider.GetRequiredService<IOrderService>().ReconcileTakeawayDeliveries(ct, staleBefore));
        }

        return updates;
    }

    private async Task PublishRealtimeAsync(IReadOnlyList<TakeawayRealtimeUpdateDTO> updates, CancellationToken ct)
    {
        if (messageBroker is { IsEnabled: true })
        {
            var payload = updates.Select(item => new TakeawayRealtimeMessage
            {
                OrderId = item.OrderId,
                RestaurantId = item.RestaurantId,
                CustomerUserId = item.CustomerUserId,
                Action = item.Action,
                OrderStatus = item.OrderStatus,
                PaymentStatus = item.PaymentStatus,
                DeliveryStatus = item.DeliveryStatus
            }).ToList();

            var published = await messageBroker.TryPublishAsync(
                RabbitMqRoutingKeys.RealtimeTakeaway,
                payload,
                ct: ct);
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
            using var scope = scopes.CreateScope();
            using var client = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("CashierRealtime");
            foreach (var chunk in updates.Chunk(100))
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, gateway + "/api/internal/takeaway/realtime");
                request.Headers.Add("x-notification-key", key);
                request.Content = JsonContent.Create(chunk);
                using var response = await client.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
            }
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Failed to push realtime takeaway updates to ApiGateway.");
        }
    }
}

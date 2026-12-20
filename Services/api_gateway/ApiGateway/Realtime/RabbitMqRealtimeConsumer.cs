using System.Text.Json;
using ApiGateway.Controllers.RestaurantManagement;
using ApiGateway.DTOs.Restaurant;
using RabbitMQ.Client;
using Shared.Common.Messaging;
using Shared.Common.Realtime;

namespace ApiGateway.Realtime;

public sealed class RabbitMqRealtimeConsumer(
    RabbitMqConnectionProvider connectionProvider,
    IRestaurantStaffRealtimePublisher staffPublisher,
    ITableSessionRealtimePublisher tableSessionPublisher,
    ITakeawayRealtimePublisher takeawayPublisher,
    ICustomerReservationRealtimePublisher customerReservationPublisher,
    IPlatformRealtimePublisher platformPublisher,
    INotificationRealtimePublisher notificationPublisher,
    ILogger<RabbitMqRealtimeConsumer> logger) : RabbitMqConsumerWorker(connectionProvider, logger)
{
    protected override IReadOnlyList<RabbitMqSubscription> GetSubscriptions()
    {
        return
        [
            new RabbitMqSubscription(
                RabbitMqRoutingKeys.QueueGatewayCashier,
                RabbitMqRoutingKeys.RealtimeCashier,
                HandleCashierAsync),
            new RabbitMqSubscription(
                RabbitMqRoutingKeys.QueueGatewayTakeaway,
                RabbitMqRoutingKeys.RealtimeTakeaway,
                HandleTakeawayAsync),
            new RabbitMqSubscription(
                RabbitMqRoutingKeys.QueueGatewayReservation,
                RabbitMqRoutingKeys.RealtimeReservation,
                HandleReservationAsync),
            new RabbitMqSubscription(
                RabbitMqRoutingKeys.QueueGatewayLoyalty,
                RabbitMqRoutingKeys.RealtimeLoyalty,
                HandleLoyaltyAsync),
            new RabbitMqSubscription(
                RabbitMqRoutingKeys.QueueGatewayIdentity,
                RabbitMqRoutingKeys.RealtimeIdentity,
                HandleIdentityAsync),
            new RabbitMqSubscription(
                RabbitMqRoutingKeys.QueueGatewayNotification,
                RabbitMqRoutingKeys.RealtimeNotification,
                HandleNotificationAsync)
        ];
    }

    private async Task HandleCashierAsync(ReadOnlyMemory<byte> body, IReadOnlyBasicProperties props, CancellationToken ct)
    {
        var events = JsonSerializer.Deserialize<List<CashierStateEvent>>(body.Span, JsonOptions)
            ?? throw new JsonException("Empty cashier realtime batch.");

        foreach (var value in events)
        {
            if (value.RestaurantId == Guid.Empty)
            {
                continue;
            }

            await staffPublisher.PublishCashierCommittedAsync(new RestaurantStaffRealtimeEvent
            {
                EventId = value.EventId,
                RestaurantId = value.RestaurantId,
                Scope = value.Scope,
                Action = value.Action,
                JointBillId = value.JointBillId,
                BillId = value.BillId,
                OrderId = value.OrderId,
                TableSessionId = value.TableSessionId,
                TableSessionIds = value.TableSessionIds,
                TableIds = value.TableIds ?? [],
                Status = value.Status,
                OccurredAt = value.OccurredAt
            }, ct);

            foreach (var sessionId in (value.TableSessionIds ?? []).Where(id => id != Guid.Empty).Distinct())
            {
                if (value.Scope == "orders")
                {
                    await tableSessionPublisher.PublishOrdersUpdatedAsync(new TableSessionOrdersRealtimeEvent
                    {
                        TableSessionId = sessionId,
                        OrderId = value.OrderId,
                        Action = value.Action
                    }, ct);
                }
                else
                {
                    await tableSessionPublisher.PublishBillingUpdatedAsync(new TableSessionBillingRealtimeEvent
                    {
                        TableSessionId = sessionId,
                        BillId = value.BillId,
                        Action = value.Action
                    }, ct);
                }
            }
        }
    }

    private async Task HandleTakeawayAsync(ReadOnlyMemory<byte> body, IReadOnlyBasicProperties props, CancellationToken ct)
    {
        var events = JsonSerializer.Deserialize<List<TakeawayRealtimeMessage>>(body.Span, JsonOptions)
            ?? throw new JsonException("Empty takeaway realtime batch.");

        foreach (var item in events)
        {
            if (item.OrderId == Guid.Empty || item.RestaurantId == Guid.Empty || string.IsNullOrWhiteSpace(item.Action))
            {
                continue;
            }

            if (item.CustomerUserId.HasValue && item.CustomerUserId.Value != Guid.Empty)
            {
                await takeawayPublisher.PublishOrderUpdatedAsync(new TakeawayOrderRealtimeEvent
                {
                    CustomerUserId = item.CustomerUserId.Value,
                    RestaurantId = item.RestaurantId,
                    OrderId = item.OrderId,
                    Action = item.Action,
                    Status = item.OrderStatus,
                    PaymentStatus = item.PaymentStatus
                }, ct);
            }

            await staffPublisher.PublishCashierAsync(
                item.RestaurantId.ToString(),
                "takeaway",
                item.Action,
                ct,
                orderId: item.OrderId);
        }
    }

    private async Task HandleReservationAsync(ReadOnlyMemory<byte> body, IReadOnlyBasicProperties props, CancellationToken ct)
    {
        var events = JsonSerializer.Deserialize<List<ReservationRealtimeMessage>>(body.Span, JsonOptions)
            ?? throw new JsonException("Empty reservation realtime batch.");

        foreach (var item in events)
        {
            if (item.ReservationId == Guid.Empty || item.RestaurantId == Guid.Empty)
            {
                continue;
            }

            await ReservationControllerBase.PublishRealtimeAsync(
                staffPublisher,
                customerReservationPublisher,
                new ReservationDto
                {
                    ReservationId = item.ReservationId,
                    RestaurantId = item.RestaurantId,
                    RestaurantName = item.RestaurantName ?? string.Empty,
                    CustomerUserRef = item.CustomerUserRef,
                    Status = item.Status ?? string.Empty,
                    TableSessionId = item.TableSessionId
                },
                item.Action,
                ct);
        }
    }

    private Task HandleLoyaltyAsync(ReadOnlyMemory<byte> body, IReadOnlyBasicProperties props, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<LoyaltyRealtimeMessage>(body.Span, JsonOptions)
            ?? throw new JsonException("Empty loyalty realtime message.");

        if (payload.RestaurantId == Guid.Empty || payload.BillId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        var action = string.IsNullOrWhiteSpace(payload.Action) ? "points_settled" : payload.Action.Trim();
        return staffPublisher.PublishCashierAsync(
            payload.RestaurantId.ToString(),
            "loyalty",
            action,
            ct,
            billId: payload.BillId);
    }

    private async Task HandleIdentityAsync(ReadOnlyMemory<byte> body, IReadOnlyBasicProperties props, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<IdentityRealtimeMessage>(body.Span, JsonOptions)
            ?? throw new JsonException("Empty identity realtime message.");

        await platformPublisher.PublishPlatformUpdatedAsync(new PlatformRealtimeEvent
        {
            Scope = payload.Scope,
            Action = payload.Action,
            UserId = payload.UserId,
            RestaurantId = payload.RestaurantId
        }, ct);

        var restaurantIds = new[] { payload.RestaurantId, payload.SourceRestaurantId, payload.TargetRestaurantId }
            .Where(id => id.HasValue && id.Value != Guid.Empty)
            .Select(id => id!.Value)
            .Distinct();
        foreach (var restaurantId in restaurantIds)
        {
            await staffPublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
            {
                RestaurantId = restaurantId,
                Scope = "staff-activity",
                Action = payload.Action
            }, ct);
        }
    }

    private Task HandleNotificationAsync(ReadOnlyMemory<byte> body, IReadOnlyBasicProperties props, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<NotificationDispatchMessage>(body.Span, JsonOptions)
            ?? throw new JsonException("Empty notification dispatch message.");

        if (payload.NotificationId == Guid.Empty || payload.RecipientUserIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return notificationPublisher.DispatchAsync(new NotificationDispatchRequest
        {
            NotificationId = payload.NotificationId,
            RestaurantId = payload.RestaurantId ?? Guid.Empty,
            Type = payload.Type,
            Title = payload.Title,
            Message = payload.Message,
            EntityType = payload.EntityType ?? string.Empty,
            EntityId = payload.EntityId ?? Guid.Empty,
            CreatedAt = payload.CreatedAt,
            RecipientUserIds = payload.RecipientUserIds.ToList()
        }, ct);
    }
}

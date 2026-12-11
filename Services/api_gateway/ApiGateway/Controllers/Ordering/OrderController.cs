using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Ordering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Ordering;

[ApiController]
[Route("api/table-sessions/{sessionId:guid}/orders")]
[RequireBearerToken(Optional = true)]
public sealed class OrderController(
    OrderGrpc.OrderGrpcClient client,
    ICartRealtimePublisher realtimePublisher,
    ITableSessionRealtimePublisher sessionRealtimePublisher,
    IKitchenRealtimePublisher kitchenRealtimePublisher,
    IRestaurantStaffRealtimePublisher staffRealtimePublisher,
    IOptions<OrderingClientSettings> settings)
    : OrderingControllerBase(settings)
{
    [HttpPost]
    public Task<IActionResult> Create(Guid sessionId, CreateOrderDTO body,
        [FromHeader(Name = "Idempotency-Key")] string key, CancellationToken ct)
    {
        return Execute(async () =>
        {
            if (!ValidLines(body.Items))
            {
                return BadRequest(new ResponseDTO("Các món trong đơn hàng không hợp lệ.", 400));
            }

            var request = new CreateOrderRequest
            {
                Access = Access(sessionId),
                IdempotencyKey = key
            };
            if (body.CartId.HasValue)
            {
                request.CartId = body.CartId.Value.ToString();
            }

            if (body.CartVersion is not null)
            {
                request.CartVersion = body.CartVersion;
            }

            if (body.TableId.HasValue)
            {
                request.TableId = body.TableId.Value.ToString();
            }

            if (!string.IsNullOrWhiteSpace(body.Channel))
            {
                request.Channel = body.Channel;
            }

            request.Items.AddRange(body.Items.Select(OrderingMapping.WriteSelection));
            var reply = await client.CreateAsync(request, Options(ct));
            if (reply.Created)
            {
                Response.Headers.Location = $"/api/table-sessions/{sessionId}/orders/{reply.Result.OrderId}";
                if (body.CartId.HasValue)
                {
                    await realtimePublisher.PublishCartUpdatedAsync(new CartRealtimeEvent
                    {
                        TableSessionId = sessionId,
                        CartId = body.CartId,
                        Action = "ordered"
                    }, ct);
                }

                await sessionRealtimePublisher.PublishOrdersUpdatedAsync(new TableSessionOrdersRealtimeEvent
                {
                    TableSessionId = sessionId,
                    OrderId = Guid.TryParse(reply.Result.OrderId, out var createdOrderId) ? createdOrderId : null,
                    Action = "created"
                }, ct);

                if (string.Equals(reply.Result.Status, "Confirmed", StringComparison.OrdinalIgnoreCase))
                {
                    await PublishKitchenUpdateAsync(reply.Result.RestaurantId, reply.Result.OrderId, "order_created", ct, reply.Result.KitchenStationIds);
                }

                await PublishWaiterOrderUpdateAsync(reply.Result.RestaurantId, sessionId, reply.Result.OrderId, "order_created", ct);
            }

            return Result(OrderingMapping.Map(reply.Result), reply.Created ? 201 : 200);
        }, ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid sessionId, Guid id, CancellationToken ct)
    {
        return Execute(async () => Result(OrderingMapping.Map(await client.GetByIdAsync(new OrderIdRequest
        {
            Access = Access(sessionId),
            OrderId = id.ToString()
        }, Options(ct)))), ct);
    }

    [HttpGet]
    public Task<IActionResult> GetAll(Guid sessionId, CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        return Execute(async () =>
        {
            var reply = await client.GetAllAsync(new OrderListRequest
            {
                Access = Access(sessionId),
                Page = page,
                PageSize = pageSize
            }, Options(ct));
            return Result(reply.Items.Select(OrderingMapping.Map).ToList());
        }, ct);
    }

    [HttpPost("{id:guid}/confirm")]
    [RequireBearerToken]
    public Task<IActionResult> Confirm(Guid sessionId, Guid id, ConfirmOrderDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.ConfirmAsync(new OrderIdRequest
            {
                Access = Access(sessionId),
                OrderId = id.ToString(),
                Version = body.Version ?? string.Empty
            }, Options(ct));
            await sessionRealtimePublisher.PublishOrdersUpdatedAsync(new TableSessionOrdersRealtimeEvent
            {
                TableSessionId = sessionId,
                OrderId = id,
                Action = "confirmed"
            }, ct);
            await PublishKitchenUpdateAsync(reply.RestaurantId, id.ToString(), "order_confirmed", ct, reply.KitchenStationIds);
            await PublishWaiterOrderUpdateAsync(reply.RestaurantId, sessionId, id.ToString(), "order_confirmed", ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/items/{orderItemId:guid}/serve")]
    [RequireBearerToken]
    public Task<IActionResult> ServeItem(Guid sessionId, Guid id, Guid orderItemId, ServeOrderItemDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new ServeOrderItemRequest
            {
                Access = Access(sessionId),
                OrderId = id.ToString(),
                OrderItemId = orderItemId.ToString()
            };

            if (!string.IsNullOrEmpty(body.Version))
            {
                request.Version = body.Version;
            }

            var reply = await client.ServeItemAsync(request, Options(ct));
            await sessionRealtimePublisher.PublishOrdersUpdatedAsync(new TableSessionOrdersRealtimeEvent
            {
                TableSessionId = sessionId,
                OrderId = id,
                Action = "served"
            }, ct);
            await PublishKitchenUpdateAsync(reply.RestaurantId, id.ToString(), "item_served", ct);
            await PublishWaiterOrderUpdateAsync(reply.RestaurantId, sessionId, id.ToString(), "item_served", ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    private Task PublishKitchenUpdateAsync(
        string? restaurantId,
        string? orderId,
        string action,
        CancellationToken ct,
        IEnumerable<string>? stationIds = null)
    {
        if (!Guid.TryParse(restaurantId, out var parsedRestaurantId) || parsedRestaurantId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        var parsedStations = stationIds?
            .Select(value => Guid.TryParse(value, out var parsed) ? parsed : Guid.Empty)
            .Where(value => value != Guid.Empty)
            .Distinct()
            .ToArray();

        return kitchenRealtimePublisher.PublishKitchenUpdatedAsync(new KitchenRealtimeEvent
        {
            RestaurantId = parsedRestaurantId,
            OrderId = Guid.TryParse(orderId, out var parsedOrderId) ? parsedOrderId : null,
            KitchenStationIds = parsedStations is { Length: > 0 } ? parsedStations : null,
            Action = action
        }, ct);
    }

    private Task PublishWaiterOrderUpdateAsync(
        string? restaurantId,
        Guid sessionId,
        string? orderId,
        string action,
        CancellationToken ct)
    {
        if (!Guid.TryParse(restaurantId, out var parsedRestaurantId) || parsedRestaurantId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
        {
            RestaurantId = parsedRestaurantId,
            Scope = "orders",
            Action = action,
            TableSessionId = sessionId,
            OrderId = Guid.TryParse(orderId, out var parsedOrderId) ? parsedOrderId : null
        }, ct);
    }
}

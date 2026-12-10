using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Ordering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ApiGateway.Controllers.Ordering;

[ApiController]
[Route("api/table-sessions/{sessionId:guid}/cancellation-requests")]
[RequireBearerToken(Optional = true)]
public sealed class CancellationRequestController(
    CancellationRequestGrpc.CancellationRequestGrpcClient client,
    ITableSessionRealtimePublisher sessionRealtimePublisher,
    IKitchenRealtimePublisher kitchenRealtimePublisher,
    IRestaurantStaffRealtimePublisher staffRealtimePublisher,
    IRestaurantStaffScopeResolver scopeResolver,
    IOptions<OrderingClientSettings> settings) : OrderingControllerBase(settings)
{
    [HttpPost]
    public Task<IActionResult> Create(Guid sessionId, CreateCancellationRequestDTO body,
        [FromHeader(Name = "Idempotency-Key")] Guid key, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.CreateAsync(new CancellationWriteRequest
            {
                Access = Access(sessionId),
                IdempotencyKey = key.ToString(),
                OrderItemId = body.OrderItemId.ToString(),
                Quantity = body.Quantity,
                Reason = body.Reason ?? ""
            }, Options(ct));
            if (reply.Created)
            {
                await PublishOrderUpdateAsync(sessionId, reply.Result.OrderId, "cancellation_requested", ct);
                if (Guid.TryParse(reply.Result.RestaurantId, out var restaurantId) && restaurantId != Guid.Empty)
                {
                    await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
                    {
                        RestaurantId = restaurantId,
                        Scope = "orders",
                        Action = "cancellation_requested",
                        TableSessionId = sessionId,
                        OrderId = Guid.TryParse(reply.Result.OrderId, out var oid) ? oid : null
                    }, ct);
                }
            }

            return Result(Map(reply.Result), reply.Created ? 201 : 200);
        }, ct);
    }

    [HttpPost("staff")]
    [RequireBearerToken]
    public Task<IActionResult> CancelByStaff(Guid sessionId, CreateCancellationRequestDTO body,
        [FromHeader(Name = "Idempotency-Key")] Guid key, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.CancelByStaffAsync(new CancellationWriteRequest
            {
                Access = Access(sessionId),
                IdempotencyKey = key.ToString(),
                OrderItemId = body.OrderItemId.ToString(),
                Quantity = body.Quantity,
                Reason = body.Reason ?? ""
            }, Options(ct));
            if (reply.Created)
            {
                await PublishOrderUpdateAsync(sessionId, reply.Result.OrderId, "cancelled_by_staff", ct);
                await PublishStaffOrderCancellationAsync(sessionId, reply.Result.OrderId, "cancelled_by_staff", includeKitchen: true, ct);
            }

            return Result(Map(reply.Result), reply.Created ? 201 : 200);
        }, ct);
    }

    [HttpPost("staff-return")]
    [RequireBearerToken]
    public Task<IActionResult> ReturnByStaff(Guid sessionId, CreateCancellationRequestDTO body,
        [FromHeader(Name = "Idempotency-Key")] Guid key, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.ReturnByStaffAsync(new CancellationWriteRequest
            {
                Access = Access(sessionId),
                IdempotencyKey = key.ToString(),
                OrderItemId = body.OrderItemId.ToString(),
                Quantity = body.Quantity,
                Reason = body.Reason ?? ""
            }, Options(ct));
            if (reply.Created)
            {
                await PublishOrderUpdateAsync(sessionId, reply.Result.OrderId, "returned_by_staff", ct);
                await PublishStaffOrderCancellationAsync(sessionId, reply.Result.OrderId, "returned_by_staff", includeKitchen: true, ct);
            }

            return Result(Map(reply.Result), reply.Created ? 201 : 200);
        }, ct);
    }

    [HttpGet]
    public Task<IActionResult> GetAll(Guid sessionId, CancellationToken ct, string? status = null, int page = 1, int pageSize = 20)
    {
        return List(Access(sessionId), status, page, pageSize, ct);
    }

    [HttpGet("/api/cancellation-requests")]
    [RequireBearerToken]
    public Task<IActionResult> GetForRestaurant(CancellationToken ct, string? status = null, int page = 1, int pageSize = 20)
    {
        return List(new OrderingAccess(), status, page, pageSize, ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid sessionId, Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            return Result(Map(await client.GetByIdAsync(new CancellationDecisionRequest
            {
                Access = Access(sessionId),
                Id = id.ToString()
            }, Options(ct))));
        }, ct);
    }

    [HttpPost("{id:guid}/approve")]
    [RequireBearerToken]
    public Task<IActionResult> Approve(Guid sessionId, Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var info = await client.ApproveAsync(new CancellationDecisionRequest
            {
                Access = Access(sessionId),
                Id = id.ToString()
            }, Options(ct));
            await PublishOrderUpdateAsync(sessionId, info.OrderId, "cancellation_approved", ct);
            await PublishStaffOrderCancellationAsync(sessionId, info.OrderId, "cancellation_approved", includeKitchen: true, ct);
            return Result(Map(info));
        }, ct);
    }

    [HttpPost("{id:guid}/reject")]
    [RequireBearerToken]
    public Task<IActionResult> Reject(Guid sessionId, Guid id, RejectCancellationRequestDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var info = await client.RejectAsync(new CancellationDecisionRequest
            {
                Access = Access(sessionId),
                Id = id.ToString(),
                Reason = body.Reason ?? ""
            }, Options(ct));
            await PublishOrderUpdateAsync(sessionId, info.OrderId, "cancellation_rejected", ct);
            await PublishStaffOrderCancellationAsync(sessionId, info.OrderId, "cancellation_rejected", includeKitchen: false, ct);
            return Result(Map(info));
        }, ct);
    }

    private Task PublishOrderUpdateAsync(Guid sessionId, string? orderId, string action, CancellationToken ct)
    {
        return sessionRealtimePublisher.PublishOrdersUpdatedAsync(new TableSessionOrdersRealtimeEvent
        {
            TableSessionId = sessionId,
            OrderId = Guid.TryParse(orderId, out var parsedOrderId) ? parsedOrderId : null,
            Action = action
        }, ct);
    }

    private async Task PublishStaffOrderCancellationAsync(
        Guid sessionId,
        string? orderId,
        string action,
        bool includeKitchen,
        CancellationToken ct)
    {
        var restaurantId = await scopeResolver.ResolveRestaurantIdAsync(HttpContext, ct);
        if (!restaurantId.HasValue)
        {
            return;
        }

        Guid? parsedOrderId = Guid.TryParse(orderId, out var oid) ? oid : null;
        if (includeKitchen)
        {
            await kitchenRealtimePublisher.PublishKitchenUpdatedAsync(new KitchenRealtimeEvent
            {
                RestaurantId = restaurantId.Value,
                OrderId = parsedOrderId,
                Action = "item_cancelled"
            }, ct);
        }

        await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
        {
            RestaurantId = restaurantId.Value,
            Scope = "orders",
            Action = action,
            TableSessionId = sessionId,
            OrderId = parsedOrderId
        }, ct);
        await staffRealtimePublisher.PublishCashierAsync(
            restaurantId.Value.ToString(),
            "billing",
            action,
            ct,
            tableSessionId: sessionId);
    }

    private Task<IActionResult> List(OrderingAccess access, string? status, int page, int pageSize, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetAllAsync(new CancellationListRequest
            {
                Access = access,
                Status = status ?? "",
                Page = page,
                PageSize = pageSize
            }, Options(ct));
            return Result(new
            {
                Items = reply.Items.Select(Map).ToArray(),
                reply.TotalCount,
                reply.Page,
                reply.PageSize
            });
        }, ct);
    }

    private static object Map(CancellationInfo value)
    {
        return new
        {
            value.CancellationRequestId,
            value.TableSessionId,
            value.OrderId,
            value.OrderNumber,
            value.OrderItemId,
            value.ItemName,
            value.Quantity,
            value.Reason,
            value.Source,
            value.RequestedByRef,
            DecidedByRef = value.HasDecidedByRef ? value.DecidedByRef : null,
            value.Status,
            value.RequestedAt,
            DecidedAt = value.HasDecidedAt ? value.DecidedAt : null,
            DecisionReason = value.HasDecisionReason ? value.DecisionReason : null
        };
    }
}

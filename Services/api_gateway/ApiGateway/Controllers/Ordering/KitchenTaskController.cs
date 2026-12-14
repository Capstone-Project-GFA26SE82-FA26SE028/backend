using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Ordering;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ApiGateway.Controllers.Ordering;

[ApiController]
[Route("api/kitchen-tasks")]
[RequireBearerToken]
public sealed class KitchenTaskController(
    KitchenTaskGrpc.KitchenTaskGrpcClient client,
    TableGrpc.TableGrpcClient tables,
    ITableSessionRealtimePublisher sessionRealtimePublisher,
    IKitchenRealtimePublisher kitchenRealtimePublisher,
    IRestaurantStaffScopeResolver scopeResolver,
    IOptions<OrderingClientSettings> settings,
    ITakeawayRealtimePublisher? takeawayRealtimePublisher = null,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null) : OrderingControllerBase(settings)
{
    [HttpGet]
    public Task<IActionResult> GetAll(
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] Guid? kitchenStationId = null,
        [FromQuery] string? status = null,
        [FromQuery] Guid? orderId = null,
        [FromQuery] Guid? tableSessionId = null)
    {
        return Execute(async () =>
        {
            var request = new KitchenTaskListRequest
            {
                Page = page,
                PageSize = pageSize
            };

            if (kitchenStationId.HasValue)
            {
                request.KitchenStationId = kitchenStationId.Value.ToString();
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                request.Status = status;
            }

            if (orderId.HasValue)
            {
                request.OrderId = orderId.Value.ToString();
            }

            if (tableSessionId.HasValue)
            {
                request.TableSessionId = tableSessionId.Value.ToString();
            }

            var reply = await client.GetAllAsync(request, Options(ct));
            var tableCodes = await GetTableCodes(reply.Items, ct);
            return Result(new
            {
                Items = reply.Items.Select(task => OrderingMapping.Map(task, tableCodes)).ToList(),
                reply.TotalCount,
                reply.Page,
                reply.PageSize
            });
        }, ct);
    }

    [HttpGet("summary")]
    public Task<IActionResult> GetSummary(CancellationToken ct, [FromQuery] Guid? kitchenStationId = null)
    {
        return Execute(async () =>
        {
            var request = new KitchenSummaryRequest();
            if (kitchenStationId.HasValue)
            {
                request.KitchenStationId = kitchenStationId.Value.ToString();
            }

            var reply = await client.GetSummaryAsync(request, Options(ct));
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetByIdAsync(new KitchenTaskIdRequest
            {
                Id = id.ToString()
            }, Options(ct));

            var tableCodes = await GetTableCodes([reply], ct);
            return Result(OrderingMapping.Map(reply, tableCodes));
        }, ct);
    }

    [HttpPatch("{id:guid}/status")]
    public Task<IActionResult> SetStatus(Guid id, KitchenTaskStatusDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new KitchenTaskStatusRequest
            {
                Id = id.ToString(),
                Status = body.Status
            };

            if (!string.IsNullOrEmpty(body.Version))
            {
                request.Version = body.Version;
            }

            var reply = await client.SetStatusAsync(request, Options(ct));
            await PublishSessionOrderUpdateAsync(reply.TableSessionId, reply.OrderId, "kitchen_status", ct);
            var publishInventory = string.Equals(body.Status, "Cooking", StringComparison.OrdinalIgnoreCase);
            await PublishTaskUpdatesAsync("task_status", reply, id, ct, publishInventory);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPatch("{id:guid}/priority")]
    public Task<IActionResult> SetPriority(Guid id, KitchenTaskPriorityDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new KitchenTaskPriorityRequest
            {
                Id = id.ToString(),
                Priority = body.Priority
            };

            if (!string.IsNullOrEmpty(body.Version))
            {
                request.Version = body.Version;
            }

            var reply = await client.SetPriorityAsync(request, Options(ct));
            await PublishKitchenUpdateAsync("task_priority", reply.OrderId, id, ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpGet("batches")]
    public Task<IActionResult> GetBatches(CancellationToken ct, [FromQuery] Guid? kitchenStationId = null)
    {
        return Execute(async () =>
        {
            var request = new KitchenBatchListRequest();
            if (kitchenStationId.HasValue)
            {
                request.KitchenStationId = kitchenStationId.Value.ToString();
            }

            var reply = await client.GetBatchesAsync(request, Options(ct));
            return Result(reply.Batches.Select(OrderingMapping.Map).ToList());
        }, ct);
    }

    [HttpPost("batches/start")]
    public Task<IActionResult> StartBatch([FromBody] KitchenBatchActionDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new KitchenBatchActionRequest();
            request.TaskIds.AddRange(body.TaskIds.Select(id => id.ToString()));

            var reply = await client.StartBatchAsync(request, Options(ct));
            if (reply.AffectedCount > 0)
            {
                var restaurantId = await PublishKitchenUpdateAsync("batch_started", null, null, ct);
                await PublishTakeawayBatchUpdatesAsync("batch_started", reply.TakeawayOrders, ct);
                if (restaurantId.HasValue && staffRealtimePublisher is not null)
                {
                    await staffRealtimePublisher.PublishInventoryUpdatedAsync(new RestaurantStaffRealtimeEvent
                    {
                        RestaurantId = restaurantId.Value,
                        Scope = "inventory",
                        Action = "kitchen_batch_deducted"
                    }, ct);
                }
            }

            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("batches/complete")]
    public Task<IActionResult> CompleteBatch([FromBody] KitchenBatchActionDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new KitchenBatchActionRequest();
            request.TaskIds.AddRange(body.TaskIds.Select(id => id.ToString()));

            var reply = await client.CompleteBatchAsync(request, Options(ct));
            if (reply.AffectedCount > 0)
            {
                await PublishKitchenUpdateAsync("batch_completed", null, null, ct);
                await PublishTakeawayBatchUpdatesAsync("batch_completed", reply.TakeawayOrders, ct);
            }

            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/remake")]
    public Task<IActionResult> RemakeTask(Guid id, [FromBody] KitchenTaskRemakeDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new KitchenTaskRemakeRequest
            {
                Id = id.ToString(),
                Reason = body.Reason
            };

            var reply = await client.RemakeTaskAsync(request, Options(ct));
            await PublishSessionOrderUpdateAsync(reply.TableSessionId, reply.OrderId, "kitchen_remake", ct);
            await PublishTaskUpdatesAsync("task_remade", reply, id, ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    private async Task<IReadOnlyDictionary<string, string>> GetTableCodes(
        IEnumerable<KitchenTaskInfo> tasks, CancellationToken ct)
    {
        var tableIds = tasks.Where(task => task.HasOriginalTableId)
            .Select(task => task.OriginalTableId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (tableIds.Length == 0)
        {
            return codes;
        }

        var request = new TableCodeListRequest();
        var restaurant = Request.Headers["x-restaurant-id"].ToString();
        if (!string.IsNullOrWhiteSpace(restaurant))
        {
            request.RestaurantId = restaurant;
        }

        request.TableIds.AddRange(tableIds);
        try
        {
            var reply = await tables.GetDisplayCodesAsync(request, Options(ct).WithDeadline(DateTime.UtcNow.AddSeconds(3)));
            foreach (var table in reply.Items)
            {
                codes[table.TableId] = table.TableCode;
            }
        }
        catch (RpcException) when (!ct.IsCancellationRequested)
        {
            // Tasks remain readable when table labels are temporarily unavailable.
        }

        return codes;
    }

    [HttpPost("fire-course")]
    public Task<IActionResult> FireCourse([FromBody] FireCourseRequestDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new FireCourseRequest
            {
                TableSessionId = body.TableSessionId.ToString(),
                Course = body.Course
            };

            if (body.OrderId.HasValue)
            {
                request.OrderId = body.OrderId.Value.ToString();
            }

            var reply = await client.FireCourseAsync(request, Options(ct));
            if (reply.ActivatedCount > 0)
            {
                await PublishSessionOrderUpdateAsync(
                    body.TableSessionId.ToString(),
                    body.OrderId?.ToString(),
                    "course_fired",
                    ct);
                await PublishKitchenUpdateAsync("course_fired", body.OrderId?.ToString(), null, ct);
            }

            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    private async Task PublishTaskUpdatesAsync(
        string action,
        KitchenTaskInfo reply,
        Guid taskId,
        CancellationToken ct,
        bool publishInventory = false)
    {
        var restaurantId = await scopeResolver.ResolveRestaurantIdAsync(HttpContext, ct);
        if (!restaurantId.HasValue)
        {
            return;
        }

        await kitchenRealtimePublisher.PublishKitchenUpdatedAsync(new KitchenRealtimeEvent
        {
            RestaurantId = restaurantId.Value,
            OrderId = Guid.TryParse(reply.OrderId, out var parsedOrderId) ? parsedOrderId : null,
            KitchenTaskId = taskId,
            KitchenStationIds = Guid.TryParse(reply.KitchenStationId, out var stationId) && stationId != Guid.Empty ? [stationId] : null,
            Action = action
        }, ct);

        if (publishInventory && staffRealtimePublisher is not null)
        {
            await staffRealtimePublisher.PublishInventoryUpdatedAsync(new RestaurantStaffRealtimeEvent
            {
                RestaurantId = restaurantId.Value,
                Scope = "inventory",
                Action = "kitchen_deducted",
                OrderId = parsedOrderId != Guid.Empty ? parsedOrderId : null
            }, ct);
        }

        if (string.Equals(reply.Channel, "Takeaway", StringComparison.OrdinalIgnoreCase)
            && parsedOrderId != Guid.Empty)
        {
            if (takeawayRealtimePublisher is not null
                && reply.HasCustomerUserId
                && Guid.TryParse(reply.CustomerUserId, out var customerUserId)
                && customerUserId != Guid.Empty)
            {
                await takeawayRealtimePublisher.PublishOrderUpdatedAsync(new TakeawayOrderRealtimeEvent
                {
                    CustomerUserId = customerUserId,
                    RestaurantId = restaurantId.Value,
                    OrderId = parsedOrderId,
                    Action = action,
                    Status = reply.HasOrderStatus ? reply.OrderStatus : null
                }, ct);
            }

            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.Value.ToString(),
                "takeaway",
                action,
                ct,
                orderId: parsedOrderId);
        }
    }

    private async Task PublishTakeawayBatchUpdatesAsync(
        string action,
        IEnumerable<TakeawayOrderTargetInfo> targets,
        CancellationToken ct)
    {
        foreach (var target in targets)
        {
            if (!Guid.TryParse(target.RestaurantId, out var restaurantId)
                || restaurantId == Guid.Empty
                || !Guid.TryParse(target.OrderId, out var orderId)
                || orderId == Guid.Empty)
            {
                continue;
            }

            if (takeawayRealtimePublisher is not null
                && Guid.TryParse(target.CustomerUserId, out var customerUserId)
                && customerUserId != Guid.Empty)
            {
                await takeawayRealtimePublisher.PublishOrderUpdatedAsync(new TakeawayOrderRealtimeEvent
                {
                    CustomerUserId = customerUserId,
                    RestaurantId = restaurantId,
                    OrderId = orderId,
                    Action = action,
                    Status = string.IsNullOrEmpty(target.Status) ? null : target.Status
                }, ct);
            }

            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.ToString(),
                "takeaway",
                action,
                ct,
                orderId: orderId);
        }
    }

    private async Task<Guid?> PublishKitchenUpdateAsync(string action, string? orderId, Guid? taskId, CancellationToken ct)
    {
        var restaurantId = await scopeResolver.ResolveRestaurantIdAsync(HttpContext, ct);
        if (!restaurantId.HasValue)
        {
            return null;
        }

        await kitchenRealtimePublisher.PublishKitchenUpdatedAsync(new KitchenRealtimeEvent
        {
            RestaurantId = restaurantId.Value,
            OrderId = Guid.TryParse(orderId, out var parsedOrderId) ? parsedOrderId : null,
            KitchenTaskId = taskId,
            Action = action
        }, ct);
        return restaurantId;
    }

    private Task PublishSessionOrderUpdateAsync(string? tableSessionId, string? orderId, string action, CancellationToken ct)
    {
        if (!Guid.TryParse(tableSessionId, out var sessionId) || sessionId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return sessionRealtimePublisher.PublishOrdersUpdatedAsync(new TableSessionOrdersRealtimeEvent
        {
            TableSessionId = sessionId,
            OrderId = Guid.TryParse(orderId, out var parsedOrderId) ? parsedOrderId : null,
            Action = action
        }, ct);
    }
}


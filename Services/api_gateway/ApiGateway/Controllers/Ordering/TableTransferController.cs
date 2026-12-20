using ApiGateway.DTOs.Ordering;
using System.Text.Json;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Ordering;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.TableTransfers;

namespace ApiGateway.Controllers.Ordering;

[ApiController]
[RequireBearerToken]
public sealed class TableTransferController(
    TableTransferGrpc.TableTransferGrpcClient client,
    IRestaurantStaffRealtimePublisher staffRealtimePublisher,
    IRestaurantStaffScopeResolver scopeResolver,
    IOptions<OrderingClientSettings> settings,
    IKitchenRealtimePublisher? kitchenRealtimePublisher = null,
    ITableSessionRealtimePublisher? sessionRealtimePublisher = null) : OrderingControllerBase(settings)
{
    [HttpPost("/api/table-sessions/{sessionId:guid}/split")]
    public Task<IActionResult> Split(Guid sessionId, TableSplitRequest body,
        [FromHeader(Name = "Idempotency-Key")] Guid key, CancellationToken ct)
    {
        return Send(sessionId, key, "Split", body.TargetTableId, body.Reason, body.Items, ct);
    }

    [HttpPost("/api/table-sessions/{sessionId:guid}/merge")]
    public Task<IActionResult> Merge(Guid sessionId, TableMergeRequest body,
        [FromHeader(Name = "Idempotency-Key")] Guid key, CancellationToken ct)
    {
        return Send(sessionId, key, "Merge", body.TargetTableId, body.Reason, [], ct);
    }

    [HttpGet("/api/table-transfers/{id:guid}")]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetAsync(new TableTransferIdRequest
            {
                OperationId = id.ToString()
            }, Options(ct));
            return Result(JsonSerializer.Deserialize<TableTransferResultDTO>(reply.Payload));
        }, ct);
    }

    private Task<IActionResult> Send(Guid sessionId, Guid key, string mode, Guid table,
        string reason, List<TableTransferLineDTO> items, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new TableTransferDTO
            {
                OperationId = key,
                SourceSessionId = sessionId,
                TargetTableId = table,
                Mode = mode,
                Reason = reason,
                Items = items
            };
            var reply = await client.ExecuteAsync(new TableTransferRequest
            {
                Payload = JsonSerializer.Serialize(request)
            }, Options(ct));
            var result = JsonSerializer.Deserialize<TableTransferResultDTO>(reply.Payload);
            var restaurantId = await scopeResolver.ResolveRestaurantIdAsync(HttpContext, ct);
            var action = mode.ToLowerInvariant();
            if (restaurantId.HasValue)
            {
                await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
                {
                    RestaurantId = restaurantId.Value,
                    Scope = "tables",
                    Action = action,
                    TableSessionId = sessionId,
                    TableId = table
                }, ct);
                await staffRealtimePublisher.PublishCashierAsync(
                    restaurantId.Value.ToString(),
                    "billing",
                    "table_transfer_" + action,
                    ct,
                    tableSessionId: sessionId);
                if (kitchenRealtimePublisher is not null)
                {
                    await kitchenRealtimePublisher.PublishKitchenUpdatedAsync(new KitchenRealtimeEvent
                    {
                        RestaurantId = restaurantId.Value,
                        Action = "table_transfer_" + action
                    }, ct);
                }
            }

            if (sessionRealtimePublisher is not null)
            {
                var sessionIds = new[] { sessionId, result?.TargetSessionId ?? Guid.Empty }
                    .Where(id => id != Guid.Empty)
                    .Distinct();
                foreach (var targetSessionId in sessionIds)
                {
                    await sessionRealtimePublisher.PublishOrdersUpdatedAsync(new TableSessionOrdersRealtimeEvent
                    {
                        TableSessionId = targetSessionId,
                        Action = "table_transfer_" + action
                    }, ct);
                    await sessionRealtimePublisher.PublishBillingUpdatedAsync(new TableSessionBillingRealtimeEvent
                    {
                        TableSessionId = targetSessionId,
                        Action = "table_transfer_" + action
                    }, ct);
                }
            }

            return Result(result);
        }, ct);
    }
}

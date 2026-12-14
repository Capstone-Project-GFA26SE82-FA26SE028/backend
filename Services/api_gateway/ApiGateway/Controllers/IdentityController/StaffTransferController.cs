using ApiGateway.Realtime;
using ApiGateway.Swagger;
using Backend.Contracts.Identity;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.IdentityController;

[ApiController]
[RequireBearerToken]
public sealed class StaffTransferController(
    StaffTransferGrpc.StaffTransferGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    IPlatformRealtimePublisher? platformRealtimePublisher = null) : IdentityControllerBase
{
    [HttpPost("api/users/{userId:guid}/restaurant-transfer")]
    public Task<IActionResult> Create(Guid userId, TransferRestaurantBody body,
        [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct)
    {
        return Execute(async () =>
        {
            if (!Guid.TryParse(key, out var id) || id == Guid.Empty || body.RestaurantId == Guid.Empty)
            {
                return BadRequest(new ResponseDTO("Cần Idempotency-Key UUID và restaurantId hợp lệ.", 400));
            }

            var reply = await client.CreateAsync(new CreateStaffTransferRequest
            {
                TransferId = id.ToString(),
                UserId = userId.ToString(),
                TargetRestaurantId = body.RestaurantId.ToString()
            }, Options(ct));
            await PublishTransferActivityAsync(reply, ct);
            return Map(reply);
        }, ct);
    }

    private async Task PublishTransferActivityAsync(StaffTransferReply reply, CancellationToken ct)
    {
        if (!reply.IsSuccess || reply.Result is null)
        {
            return;
        }

        Guid? sourceId = Guid.TryParse(reply.Result.SourceRestaurantId, out var sid) && sid != Guid.Empty ? sid : null;
        Guid? targetId = Guid.TryParse(reply.Result.TargetRestaurantId, out var tid) && tid != Guid.Empty ? tid : null;

        if (platformRealtimePublisher is not null)
        {
            await platformRealtimePublisher.PublishPlatformUpdatedAsync(new PlatformRealtimeEvent
            {
                Scope = "staff-transfer",
                Action = "staff_transferred",
                UserId = Guid.TryParse(reply.Result.UserId, out var uid) && uid != Guid.Empty ? uid : null,
                RestaurantId = targetId,
                TransferId = Guid.TryParse(reply.Result.Id, out var trId) && trId != Guid.Empty ? trId : null
            }, ct);
        }

        if (staffRealtimePublisher is null)
        {
            return;
        }

        if (sourceId.HasValue)
        {
            await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
            {
                RestaurantId = sourceId.Value,
                Scope = "staff-activity",
                Action = "staff_transferred_out"
            }, ct);
        }

        if (targetId.HasValue)
        {
            await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
            {
                RestaurantId = targetId.Value,
                Scope = "staff-activity",
                Action = "staff_transferred_in"
            }, ct);
        }
    }

    [HttpGet("api/staff-transfers/{id:guid}")]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async () => Map(await client.GetByIdAsync(new StaffTransferIdRequest
        {
            TransferId = id.ToString()
        }, Options(ct))), ct);
    }

    private IActionResult Map(StaffTransferReply reply)
    {
        var item = reply.Result;
        return StatusCode(reply.StatusCode, new ResponseDTO(reply.Message, reply.StatusCode, reply.IsSuccess,
            item is null ? null : new
            {
                item.Id,
                item.UserId,
                item.SourceRestaurantId,
                item.TargetRestaurantId,
                item.Status,
                item.Message,
                CreatedAt = item.CreatedAt?.ToDateTime(),
                CompletedAt = item.CompletedAt?.ToDateTime()
            }));
    }
}

public sealed class TransferRestaurantBody
{
    public Guid RestaurantId { get; set; }
}

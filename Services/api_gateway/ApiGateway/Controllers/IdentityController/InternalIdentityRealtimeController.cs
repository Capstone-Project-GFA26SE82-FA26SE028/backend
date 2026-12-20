using ApiGateway.Controllers.Notifications;
using ApiGateway.Realtime;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.IdentityController;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/internal/identity")]
public sealed class InternalIdentityRealtimeController(
    IPlatformRealtimePublisher platformRealtimePublisher,
    IRestaurantStaffRealtimePublisher staffRealtimePublisher,
    IConfiguration configuration) : ControllerBase
{
    [HttpPost("realtime")]
    public async Task<IActionResult> Publish([FromBody] InternalIdentityRealtimeRequest payload, CancellationToken ct)
    {
        if (!InternalNotificationController.HasValidServiceKey(configuration, Request))
        {
            return StatusCode(403, new ResponseDTO("Không có quyền phát thông báo nội bộ.", 403));
        }

        await platformRealtimePublisher.PublishPlatformUpdatedAsync(new PlatformRealtimeEvent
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
            await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
            {
                RestaurantId = restaurantId,
                Scope = "staff-activity",
                Action = payload.Action
            }, ct);
        }

        return Ok(new ResponseDTO("Thành công.", 200, true, null));
    }
}

public sealed class InternalIdentityRealtimeRequest
{
    public string Scope { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public Guid? UserId { get; set; }
    public Guid? RestaurantId { get; set; }
    public Guid? SourceRestaurantId { get; set; }
    public Guid? TargetRestaurantId { get; set; }
}

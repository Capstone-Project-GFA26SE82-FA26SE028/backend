using ApiGateway.Controllers.Notifications;
using ApiGateway.Realtime;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/internal/loyalty/realtime")]
public sealed class InternalLoyaltyRealtimeController(
    IRestaurantStaffRealtimePublisher staffRealtimePublisher,
    IConfiguration configuration) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Publish([FromBody] InternalLoyaltyRealtimeRequest payload, CancellationToken ct)
    {
        if (!InternalNotificationController.HasValidServiceKey(configuration, Request))
        {
            return StatusCode(403, new ResponseDTO("Không có quyền phát sự kiện nội bộ.", 403));
        }

        if (payload is null || payload.RestaurantId == Guid.Empty || payload.BillId == Guid.Empty)
        {
            return BadRequest(new ResponseDTO("Sự kiện điểm thành viên không hợp lệ.", 400));
        }

        var action = string.IsNullOrWhiteSpace(payload.Action) ? "points_settled" : payload.Action.Trim();
        await staffRealtimePublisher.PublishCashierAsync(
            payload.RestaurantId.ToString(),
            "loyalty",
            action,
            ct,
            billId: payload.BillId);

        return Ok(new ResponseDTO("Thành công.", 200, true, null));
    }
}

public sealed class InternalLoyaltyRealtimeRequest
{
    public Guid RestaurantId { get; set; }

    public Guid CustomerId { get; set; }

    public Guid BillId { get; set; }

    public string Action { get; set; } = string.Empty;
}

using ApiGateway.Controllers.Notifications;
using ApiGateway.Realtime;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Ordering;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/internal/takeaway/realtime")]
public sealed class InternalTakeawayRealtimeController(
    ITakeawayRealtimePublisher takeawayRealtimePublisher,
    IRestaurantStaffRealtimePublisher staffRealtimePublisher,
    IConfiguration configuration) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Publish([FromBody] IReadOnlyList<TakeawayRealtimeDispatchItem> events, CancellationToken ct)
    {
        if (!InternalNotificationController.HasValidServiceKey(configuration, Request))
        {
            return StatusCode(403, new ResponseDTO("Không có quyền phát sự kiện đơn mang đi nội bộ.", 403));
        }

        if (events is null || events.Count is < 1 or > 100 || events.Any(item =>
                item is null
                || item.OrderId == Guid.Empty
                || item.RestaurantId == Guid.Empty
                || string.IsNullOrWhiteSpace(item.Action)))
        {
            return BadRequest(new ResponseDTO("Sự kiện đơn mang đi không hợp lệ.", 400));
        }

        foreach (var item in events)
        {
            if (item.CustomerUserId.HasValue && item.CustomerUserId.Value != Guid.Empty)
            {
                await takeawayRealtimePublisher.PublishOrderUpdatedAsync(new TakeawayOrderRealtimeEvent
                {
                    CustomerUserId = item.CustomerUserId.Value,
                    RestaurantId = item.RestaurantId,
                    OrderId = item.OrderId,
                    Action = item.Action,
                    Status = item.OrderStatus,
                    PaymentStatus = item.PaymentStatus
                }, ct);
            }

            await staffRealtimePublisher.PublishCashierAsync(
                item.RestaurantId.ToString(),
                "takeaway",
                item.Action,
                ct,
                orderId: item.OrderId);
        }

        return Ok(new ResponseDTO("Thành công.", 200, true, null));
    }

    public sealed class TakeawayRealtimeDispatchItem
    {
        public Guid OrderId { get; set; }
        public Guid RestaurantId { get; set; }
        public Guid? CustomerUserId { get; set; }
        public string Action { get; set; } = "";
        public string? OrderStatus { get; set; }
        public string? PaymentStatus { get; set; }
        public string? DeliveryStatus { get; set; }
    }
}

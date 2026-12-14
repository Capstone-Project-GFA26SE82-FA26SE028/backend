using ApiGateway.Controllers.Notifications;
using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.RestaurantManagement;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/internal/reservations")]
public sealed class InternalReservationRealtimeController(
    IRestaurantStaffRealtimePublisher staffRealtimePublisher,
    ICustomerReservationRealtimePublisher customerRealtimePublisher,
    IConfiguration configuration) : ControllerBase
{
    [HttpPost("realtime")]
    public async Task<IActionResult> Publish(
        [FromBody] IReadOnlyList<InternalReservationRealtimeRequest> events,
        CancellationToken ct)
    {
        if (!InternalNotificationController.HasValidServiceKey(configuration, Request))
        {
            return StatusCode(403, new ResponseDTO("Không có quyền phát thông báo nội bộ.", 403));
        }

        foreach (var item in events)
        {
            await ReservationControllerBase.PublishRealtimeAsync(
                staffRealtimePublisher,
                customerRealtimePublisher,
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

        return Ok(new ResponseDTO("Thành công.", 200, true, null));
    }
}

public sealed class InternalReservationRealtimeRequest
{
    public Guid ReservationId { get; set; }
    public Guid RestaurantId { get; set; }
    public string? RestaurantName { get; set; }
    public Guid? CustomerUserRef { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Status { get; set; }
    public Guid? TableSessionId { get; set; }
}

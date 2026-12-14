using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using ApiGateway.Swagger;
using Backend.Contracts.Restaurant;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.RestaurantManagement;

[ApiController]
[Route("api/customers/me/reservations")]
[RequireBearerToken]
public sealed class MyReservationController(
    ReservationGrpc.ReservationGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    ICustomerReservationRealtimePublisher? customerRealtimePublisher = null)
    : ReservationControllerBase
{
    [HttpGet]
    public Task<IActionResult> GetAll(
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null)
    {
        return Execute(async () =>
        {
            var request = new MyReservationListRequest
            {
                Page = page,
                PageSize = pageSize
            };
            if (status is not null)
            {
                request.Status = status;
            }

            var reply = await client.GetMyReservationsAsync(request, Options(ct));
            return new PageResult<ReservationDto>
            {
                Items = reply.Items.Select(Map).ToList(),
                TotalCount = reply.TotalCount,
                Page = reply.Page,
                PageSize = reply.PageSize
            };
        }, ct, "Lấy danh sách đặt bàn của tôi thành công.");
    }

    [HttpPost("{id:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var dto = Map(await client.CancelByCustomerAsync(new ReservationIdRequest
            {
                ReservationId = id.ToString()
            }, Options(ct)));
            if (staffRealtimePublisher is not null)
            {
                await PublishRealtimeAsync(staffRealtimePublisher, customerRealtimePublisher, dto, "cancelled", ct);
            }

            return dto;
        }, ct, "Đã hủy yêu cầu đặt bàn thành công.");
    }
}

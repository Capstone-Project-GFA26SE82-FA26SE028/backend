using ApiGateway.DTOs.Restaurant;
using ApiGateway.Swagger;
using Backend.Contracts.Restaurant;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.RestaurantManagement;

[ApiController]
[Route("api/customers/me/reservations")]
[RequireBearerToken]
public sealed class MyReservationController(ReservationGrpc.ReservationGrpcClient client)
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
}

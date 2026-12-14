using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using ApiGateway.Swagger;
using Backend.Contracts.Restaurant;
using Microsoft.AspNetCore.Mvc;

namespace ApiGateway.Controllers.RestaurantManagement;

[ApiController]
[Route("api/restaurants/{restaurantId}/staff")]
[RequireBearerToken]
public sealed class RestaurantStaffController(
    RestaurantStaffGrpc.RestaurantStaffGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    IPlatformRealtimePublisher? platformRealtimePublisher = null) : ReservationControllerBase
{
    [HttpPost]
    public Task<IActionResult> Create(Guid restaurantId, AssignRestaurantStaffDto body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var dto = Map(await client.CreateAsync(new RestaurantStaffRequest
            {
                RestaurantId = restaurantId.ToString(),
                UserIdRef = body.UserIdRef.ToString()
            }, Options(ct)));
            await PublishStaffActivityAsync(restaurantId, "staff_assigned", ct);
            return dto;
        }, ct, "Đã tạo phân công nhà hàng thành công.", 201);
    }

    [HttpGet]
    public Task<IActionResult> GetAll(Guid restaurantId, CancellationToken ct)
    {
        return Execute(async () => (await client.GetAllAsync(new RestaurantStaffListRequest
        {
            RestaurantId = restaurantId.ToString()
        }, Options(ct))).Items.Select(Map).ToArray(), ct, "Lấy danh sách phân công nhà hàng thành công.");
    }

    [HttpDelete("{userIdRef}")]
    public Task<IActionResult> Delete(Guid restaurantId, Guid userIdRef, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var dto = Map(await client.DeleteAsync(new RestaurantStaffRequest
            {
                RestaurantId = restaurantId.ToString(),
                UserIdRef = userIdRef.ToString()
            }, Options(ct)));
            await PublishStaffActivityAsync(restaurantId, "staff_removed", ct);
            return dto;
        }, ct, "Đã thu hồi phân công nhà hàng thành công.");
    }

    private async Task PublishStaffActivityAsync(Guid restaurantId, string action, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            return;
        }

        if (platformRealtimePublisher is not null)
        {
            await platformRealtimePublisher.PublishPlatformUpdatedAsync(new PlatformRealtimeEvent
            {
                Scope = "users",
                Action = action,
                RestaurantId = restaurantId
            }, ct);
        }

        if (staffRealtimePublisher is not null)
        {
            await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
            {
                RestaurantId = restaurantId,
                Scope = "staff-activity",
                Action = action
            }, ct);
        }
    }

    private static RestaurantStaffDto Map(RestaurantStaffInfo value)
    {
        return new RestaurantStaffDto
        {
            RestaurantId = Guid.Parse(value.RestaurantId),
            UserIdRef = Guid.Parse(value.UserIdRef),
            IsActive = value.IsActive,
            FullName = value.HasFullName ? value.FullName : null,
            UserName = value.HasUserName ? value.UserName : null,
            Email = value.HasEmail ? value.Email : null,
            RoleId = value.HasRoleId ? value.RoleId : null,
            AvatarUrl = value.HasAvatarUrl ? value.AvatarUrl : null
        };
    }
}

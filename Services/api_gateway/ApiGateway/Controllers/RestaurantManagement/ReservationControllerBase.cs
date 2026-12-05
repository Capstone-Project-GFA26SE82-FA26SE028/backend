using System.Globalization;
using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.RestaurantManagement;

public abstract class ReservationControllerBase : ControllerBase
{
    internal static async Task PublishRealtimeAsync(
        IRestaurantStaffRealtimePublisher staffRealtimePublisher,
        ICustomerReservationRealtimePublisher? customerRealtimePublisher,
        ReservationDto dto,
        string action,
        CancellationToken ct)
    {
        await staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
        {
            RestaurantId = dto.RestaurantId,
            Scope = "reservations",
            Action = action,
            ReservationId = dto.ReservationId,
            TableSessionId = dto.TableSessionId
        }, ct);
        if (customerRealtimePublisher is not null
            && dto.CustomerUserRef is Guid customerUserId
            && customerUserId != Guid.Empty)
        {
            await customerRealtimePublisher.PublishReservationUpdatedAsync(new CustomerReservationRealtimeEvent
            {
                CustomerUserId = customerUserId,
                RestaurantId = dto.RestaurantId,
                ReservationId = dto.ReservationId,
                RestaurantName = dto.RestaurantName,
                Action = action,
                Status = dto.Status,
                AssignedAreaName = dto.AssignedAreaName,
                AssignedTableCodes = dto.AssignedTableCodes
            }, ct);
        }
    }
    internal static ReservationDto Map(ReservationInfo reservation)
    {
        return new ReservationDto
        {
            ReservationId = Guid.Parse(reservation.ReservationId),
            RestaurantId = Guid.Parse(reservation.RestaurantId),
            RestaurantName = reservation.RestaurantName,
            CustomerUserRef = reservation.HasCustomerUserRef ? Guid.Parse(reservation.CustomerUserRef) : null,
            RequestedAreaId = reservation.HasRequestedAreaId ? Guid.Parse(reservation.RequestedAreaId) : null,
            ContactName = reservation.ContactName,
            Phone = reservation.Phone,
            PartySize = reservation.PartySize,
            StartAt = Timestamp(reservation.StartAt),
            EndAt = Timestamp(reservation.EndAt),
            HoldUntil = reservation.HasHoldUntil ? Timestamp(reservation.HoldUntil) : null,
            Status = reservation.Status,
            ApprovedByRef = reservation.HasApprovedByRef ? Guid.Parse(reservation.ApprovedByRef) : null,
            ConfirmedAt = reservation.HasConfirmedAt ? Timestamp(reservation.ConfirmedAt) : null,
            CancelledAt = reservation.HasCancelledAt ? Timestamp(reservation.CancelledAt) : null,
            CancelledByRef = reservation.HasCancelledByRef ? Guid.Parse(reservation.CancelledByRef) : null,
            AssignedRestaurantId = reservation.HasAssignedRestaurantId ? Guid.Parse(reservation.AssignedRestaurantId) : null,
            AssignedAreaId = reservation.HasAssignedAreaId ? Guid.Parse(reservation.AssignedAreaId) : null,
            AssignedAreaName = reservation.HasAssignedAreaName ? reservation.AssignedAreaName : null,
            HasConsistentAssignment = reservation.HasConsistentAssignment,
            TableSessionId = reservation.HasTableSessionId ? Guid.Parse(reservation.TableSessionId) : null,
            AssignedTableIds = reservation.AssignedTableIds.Select(Guid.Parse).ToArray(),
            AssignedTableCodes = reservation.AssignedTableCodes.ToArray()
        };
    }

    internal static DateTimeOffset Timestamp(string value)
    {
        return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }
    protected CallOptions Options(CancellationToken ct)
    {
        var headers = new Metadata();
        var authorization = Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(authorization))
        {
            headers.Add("authorization", authorization);
        }

        return new CallOptions(headers: headers, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: ct);
    }

    protected async Task<IActionResult> Execute(Func<Task<object>> action, CancellationToken ct, string message, int status = 200)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return StatusCode(status, new ResponseDTO(message, status, true, await action()));
        }
        catch (RpcException exception) when (!ct.IsCancellationRequested)
        {
            var code = exception.StatusCode switch
            {
                Grpc.Core.StatusCode.InvalidArgument => 400,
                Grpc.Core.StatusCode.Unauthenticated => 401,
                Grpc.Core.StatusCode.PermissionDenied => 403,
                Grpc.Core.StatusCode.NotFound => 404,
                Grpc.Core.StatusCode.FailedPrecondition or Grpc.Core.StatusCode.AlreadyExists or Grpc.Core.StatusCode.Aborted => 409,
                Grpc.Core.StatusCode.Unavailable => 503,
                Grpc.Core.StatusCode.DeadlineExceeded => 504,
                _ => 502
            };
            var detail = code switch
            {
                401 => "Tài khoản hoặc phiên đăng nhập không hợp lệ.",
                403 => string.IsNullOrWhiteSpace(exception.Status.Detail)
                    ? "Bạn không có quyền thực hiện thao tác này tại nhà hàng."
                    : exception.Status.Detail,
                503 when exception.Status.Detail.StartsWith("Cấu hình thời lượng đặt bàn", StringComparison.Ordinal)
                    || exception.Status.Detail.StartsWith("Múi giờ kinh doanh của nhà hàng", StringComparison.Ordinal)
                    => exception.Status.Detail,
                >= 500 => "Hệ thống hiện đang bận hoặc tạm thời không khả dụng, vui lòng thử lại sau.",
                _ => exception.Status.Detail
            };
            return StatusCode(code, new ResponseDTO(detail, code));
        }
    }

}

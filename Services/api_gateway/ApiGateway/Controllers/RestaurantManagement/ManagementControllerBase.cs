using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using ApiGateway.DTOs.Restaurant;
using ApiGateway.Exceptions;
using ApiGateway.Realtime;
using Backend.Contracts.Restaurant;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.RestaurantManagement;

public abstract class ManagementControllerBase : ControllerBase
{
    protected CallOptions Options(CancellationToken ct)
    {
        var headers = new Metadata();
        var auth = Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(auth))
        {
            headers.Add("authorization", auth);
        }

        return new CallOptions(headers, DateTime.UtcNow.AddSeconds(15), ct);
    }

    protected async Task<IActionResult> Execute(Func<Task<object?>> action, CancellationToken ct, int status = 200)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await action();
            if (result is IActionResult response)
            {
                return response;
            }

            return StatusCode(status, new ResponseDTO("Thành công.", status, true, result));
        }
        catch (GatewayRequestException ex)
        {
            return StatusCode(ex.StatusCode, new ResponseDTO(ex.Message, ex.StatusCode));
        }
        catch (RpcException ex) when (!ct.IsCancellationRequested)
        {
            var code = ex.StatusCode switch
            {
                Grpc.Core.StatusCode.InvalidArgument => 400,
                Grpc.Core.StatusCode.Unauthenticated => 401,
                Grpc.Core.StatusCode.PermissionDenied => 403,
                Grpc.Core.StatusCode.NotFound => 404,
                Grpc.Core.StatusCode.AlreadyExists or Grpc.Core.StatusCode.FailedPrecondition or Grpc.Core.StatusCode.Aborted => 409,
                Grpc.Core.StatusCode.Unavailable => 503,
                Grpc.Core.StatusCode.DeadlineExceeded => 504,
                _ => 502
            };
            var message = code < 500 ? ex.Status.Detail : "Hệ thống hiện đang bận hoặc tạm thời không khả dụng, vui lòng thử lại sau.";
            return StatusCode(code, new ResponseDTO(message, code));
        }
    }

    protected async Task PublishTableScopeUpdateAsync(
        IRestaurantStaffRealtimePublisher? staffRealtimePublisher,
        AreaGrpc.AreaGrpcClient? areaClient,
        string? areaId,
        Guid? tableId,
        string action,
        CancellationToken ct)
    {
        if (staffRealtimePublisher is null || areaClient is null || !Guid.TryParse(areaId, out var parsedAreaId) || parsedAreaId == Guid.Empty)
        {
            return;
        }

        try
        {
            var area = await areaClient.GetByIdAsync(new IdRequest { Id = parsedAreaId.ToString() }, Options(ct));
            await PublishTableScopeUpdateAsync(staffRealtimePublisher, area.RestaurantId, tableId, action, ct);
        }
        catch (RpcException) when (!ct.IsCancellationRequested)
        {
            // Mutation already succeeded; skip realtime broadcast if area lookup fails.
        }
    }

    protected Task PublishTableScopeUpdateAsync(
        IRestaurantStaffRealtimePublisher? staffRealtimePublisher,
        string? restaurantId,
        Guid? tableId,
        string action,
        CancellationToken ct)
    {
        if (staffRealtimePublisher is null || !Guid.TryParse(restaurantId, out var parsedRestaurantId) || parsedRestaurantId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return staffRealtimePublisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
        {
            RestaurantId = parsedRestaurantId,
            Scope = "tables",
            Action = action,
            TableId = tableId
        }, ct);
    }
}

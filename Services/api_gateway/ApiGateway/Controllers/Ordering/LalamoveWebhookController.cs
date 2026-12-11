using System.Text;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Ordering;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Ordering;

[ApiController]
[Route("api/delivery/lalamove/webhook")]
public sealed class LalamoveWebhookController(
    OrderGrpc.OrderGrpcClient client,
    IOptions<OrderingClientSettings> settings,
    ITakeawayRealtimePublisher? takeawayRealtimePublisher = null,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null) : ControllerBase
{
    [HttpGet]
    [HttpHead]
    public IActionResult Verify()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(new ResponseDTO("Lalamove webhook endpoint ready.", 200, true, new
        {
            ready = true
        }));
    }

    [HttpPost]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> Process(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        string rawBody;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            rawBody = await reader.ReadToEndAsync(ct);
        }

        var trimmed = rawBody.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed == "{}")
        {
            // Lalamove Partner Portal sends an empty/minimal probe when validating a newly saved webhook URL.
            return Ok(new ResponseDTO("Webhook endpoint verified.", 200, true, new
            {
                received = true
            }));
        }

        if (Encoding.UTF8.GetByteCount(rawBody) > 65536)
        {
            return BadRequest(new ResponseDTO("Dữ liệu webhook Lalamove vượt quá 64 KiB.", 400));
        }

        try
        {
            var result = await client.ProcessLalamoveWebhookAsync(new LalamoveWebhookRequest
            {
                RawBody = rawBody,
                RequestPath = Request.Path.Value ?? "/api/delivery/lalamove/webhook"
            }, deadline: DateTime.UtcNow.AddSeconds(settings.Value.TimeoutSeconds), cancellationToken: ct);

            if (result.Received)
            {
                var orderId = result.HasOrderId ? CashierRealtimeExtensions.ParseGuidOrNull(result.OrderId) : null;
                var restaurantId = result.HasRestaurantId ? CashierRealtimeExtensions.ParseGuidOrNull(result.RestaurantId) : null;
                var customerUserId = result.HasCustomerUserId ? CashierRealtimeExtensions.ParseGuidOrNull(result.CustomerUserId) : null;

                if (takeawayRealtimePublisher is not null
                    && customerUserId.HasValue
                    && restaurantId.HasValue
                    && orderId.HasValue)
                {
                    await takeawayRealtimePublisher.PublishOrderUpdatedAsync(new TakeawayOrderRealtimeEvent
                    {
                        CustomerUserId = customerUserId.Value,
                        RestaurantId = restaurantId.Value,
                        OrderId = orderId.Value,
                        Action = "delivery_updated",
                        Status = result.HasOrderStatus ? result.OrderStatus : null
                    }, ct);
                }

                if (restaurantId.HasValue && orderId.HasValue)
                {
                    await staffRealtimePublisher.PublishCashierAsync(
                        restaurantId.Value.ToString(),
                        "takeaway",
                        "delivery_updated",
                        ct,
                        orderId: orderId);
                }
            }

            return Ok(new ResponseDTO("Đã nhận webhook Lalamove thành công.", 200, true, new
            {
                received = result.Received
            }));
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            var status = error.StatusCode switch
            {
                Grpc.Core.StatusCode.InvalidArgument => 400,
                Grpc.Core.StatusCode.PermissionDenied or Grpc.Core.StatusCode.Unauthenticated => 401,
                Grpc.Core.StatusCode.AlreadyExists or Grpc.Core.StatusCode.Aborted => 409,
                Grpc.Core.StatusCode.DeadlineExceeded => 504,
                _ => 503
            };
            return StatusCode(status, new ResponseDTO(error.Status.Detail, status));
        }
    }
}

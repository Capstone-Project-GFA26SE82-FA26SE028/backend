using System.Globalization;
using ApiGateway.Settings;
using Backend.Contracts.Billing;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[Route("api/table-sessions/{sessionId:guid}/receipt")]
public sealed class GuestReceiptController(
    GuestReceiptGrpc.GuestReceiptGrpcClient client,
    IOptions<BillingClientSettings> settings) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> GetReceipt(Guid sessionId, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.GetReceiptAsync(new GuestReceiptRequest
            {
                TableSessionId = sessionId.ToString(),
                GuestToken = GuestToken(sessionId)
            }, options);
            return MapReceipt(reply);
        }, ct);
    }

    [HttpPost("orders/{orderRef:guid}/feedback-access")]
    public Task<IActionResult> CreateFeedbackAccess(Guid sessionId, Guid orderRef, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.CreateFeedbackAccessAsync(new GuestFeedbackAccessRequest
            {
                TableSessionId = sessionId.ToString(),
                OrderRef = orderRef.ToString(),
                GuestToken = GuestToken(sessionId)
            }, options);
            return new
            {
                OrderRef = Guid.Parse(reply.OrderRef),
                reply.AccessToken,
                ExpiresAt = DateTimeOffset.Parse(reply.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            };
        }, ct);
    }

    private string GuestToken(Guid sessionId)
    {
        return Request.Cookies[$"guest_access_{sessionId:N}"] ?? string.Empty;
    }

    private async Task<IActionResult> Execute(Func<CallOptions, Task<object>> action, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var options = new CallOptions(
            deadline: DateTime.UtcNow.AddSeconds(settings.Value.TimeoutSeconds),
            cancellationToken: ct);
        try
        {
            var value = await action(options);
            return StatusCode(200, new ResponseDTO("Thành công.", 200, true, value));
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            var code = error.StatusCode switch
            {
                Grpc.Core.StatusCode.InvalidArgument => 400,
                Grpc.Core.StatusCode.Unauthenticated => 401,
                Grpc.Core.StatusCode.PermissionDenied => 403,
                Grpc.Core.StatusCode.NotFound => 404,
                Grpc.Core.StatusCode.AlreadyExists or Grpc.Core.StatusCode.Aborted or Grpc.Core.StatusCode.FailedPrecondition => 409,
                Grpc.Core.StatusCode.Unavailable => 503,
                Grpc.Core.StatusCode.DeadlineExceeded => 504,
                _ => 502
            };
            var message = code is 502 or 503 or 504
                ? "Hệ thống hiện đang bận hoặc tạm thời không khả dụng, vui lòng thử lại sau."
                : error.Status.Detail;
            var errorCode = error.Trailers.GetValue("billing-error-code");
            var amount = decimal.TryParse(error.Trailers.GetValue("billing-error-amount"), NumberStyles.Number,
                CultureInfo.InvariantCulture, out var parsed) ? parsed : (decimal?)null;
            var result = errorCode is null ? null : new { Status = errorCode, Amount = amount };
            return StatusCode(code, new ResponseDTO(message, code, result: result));
        }
    }

    private static decimal Number(string value)
    {
        return decimal.Parse(value, CultureInfo.InvariantCulture);
    }

    private static object MapReceipt(GuestReceiptInfo value)
    {
        return new
        {
            BillId = Guid.Parse(value.BillId),
            value.BillNumber,
            TableSessionId = Guid.Parse(value.TableSessionId),
            RestaurantId = Guid.Parse(value.RestaurantId),
            value.SessionStatus,
            value.Status,
            value.Currency,
            SubTotal = Number(value.SubTotal),
            DiscountAmount = Number(value.DiscountAmount),
            VatAmount = Number(value.VatAmount),
            ServiceAmount = Number(value.ServiceAmount),
            TotalAmount = Number(value.TotalAmount),
            AmountPaid = Number(value.AmountPaid),
            value.PaymentMethod,
            PaymentMethods = value.PaymentMethods.ToArray(),
            PaidAt = DateTimeOffset.Parse(value.PaidAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            Payments = value.Payments.Select(payment => new
            {
                PaymentId = Guid.Parse(payment.PaymentId),
                payment.MethodCode,
                Amount = Number(payment.Amount),
                PaidAt = DateTimeOffset.Parse(payment.PaidAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            }).ToArray(),
            Items = value.Items.Select(item => new
            {
                BillLineId = Guid.Parse(item.BillLineId),
                OrderRef = Guid.Parse(item.OrderRef),
                OrderItemRef = Guid.Parse(item.OrderItemRef),
                ItemId = Guid.Parse(item.ItemId),
                item.Name,
                Quantity = Number(item.Quantity),
                UnitPrice = Number(item.UnitPrice),
                LineTotal = Number(item.LineTotal),
                Options = item.Options.Select(option => new
                {
                    OptionId = Guid.Parse(option.OptionId),
                    option.Name,
                    option.Quantity,
                    ExtraPrice = Number(option.ExtraPrice)
                }).ToArray()
            }).ToArray(),
            Orders = value.Orders.Select(order => new
            {
                OrderRef = Guid.Parse(order.OrderRef),
                order.ItemCount,
                order.HasFeedback,
                FeedbackId = order.HasFeedbackId ? Guid.Parse(order.FeedbackId) : (Guid?)null,
                SubmittedAt = order.HasSubmittedAt
                    ? DateTimeOffset.Parse(order.SubmittedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                    : (DateTimeOffset?)null
            }).ToArray()
        };
    }
}

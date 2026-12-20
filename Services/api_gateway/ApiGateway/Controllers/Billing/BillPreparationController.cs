using System.Globalization;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Billing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[RequireBearerToken]
[Route("api/table-sessions/{sessionId:guid}/payment-requests/{id:guid}")]
public sealed class BillPreparationController(
    BillCheckoutGrpc.BillCheckoutGrpcClient client,
    IOptions<BillingClientSettings> settings,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    ITableSessionRealtimePublisher? sessionRealtimePublisher = null) : BillingControllerBase(settings)
{
    [HttpPost("prepare")]
    public Task<IActionResult> Prepare(Guid sessionId, Guid id, CancellationToken ct)
    {
        return ExecutePrepared(sessionId, id, "bill_prepared", client.PrepareAsync, ct);
    }

    [HttpPost("/api/table-sessions/{sessionId:guid}/checkout/prepare-at-counter")]
    public Task<IActionResult> PrepareAtCounter(Guid sessionId, [FromHeader(Name = "Idempotency-Key")] Guid checkoutId, CancellationToken ct)
    {
        return ExecutePrepared(sessionId, checkoutId, "bill_prepared_at_counter", client.PrepareAtCounterAsync, ct);
    }

    [HttpPost("/api/table-sessions/{sessionId:guid}/checkout/{id:guid}/present-at-counter")]
    public Task<IActionResult> PresentAtCounter(Guid sessionId, Guid id, CancellationToken ct)
    {
        return ExecutePrepared(sessionId, id, "bill_presented_at_counter", client.PresentAtCounterAsync, ct);
    }

    [HttpPost("/api/table-sessions/{sessionId:guid}/checkout/{id:guid}/recall")]
    public Task<IActionResult> Recall(Guid sessionId, Guid id, CancellationToken ct)
    {
        return ExecutePrepared(sessionId, id, "bill_recalled", client.RecallAsync, ct);
    }

    [HttpPost("/api/table-sessions/{sessionId:guid}/checkout/{id:guid}/cancel-bill")]
    public Task<IActionResult> CancelBill(Guid sessionId, Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.CancelBillAsync(RequestFor(sessionId, id), options);
            var billId = Guid.Parse(reply.BillId);
            if (sessionRealtimePublisher is not null)
            {
                await sessionRealtimePublisher.PublishBillingUpdatedAsync(new TableSessionBillingRealtimeEvent
                {
                    TableSessionId = sessionId,
                    CheckoutId = Guid.Parse(reply.CheckoutId),
                    BillId = billId,
                    Action = reply.OrderingReopened ? "bill_cancelled" : "bill_cancelling"
                }, ct);
            }

            return new
            {
                CheckoutId = Guid.Parse(reply.CheckoutId),
                TableSessionId = Guid.Parse(reply.TableSessionId),
                BillId = billId,
                Status = reply.OrderingReopened ? "Cancelled" : "Cancelling",
                BillStatus = "Cancelled",
                CheckoutStatus = reply.Status,
                reply.OrderingReopened,
                reply.CanPreview,
                CanCreateJointBill = reply.CanPreview
            };
        }, ct);
    }

    [HttpGet("bill")]
    public Task<IActionResult> GetPrepared(Guid sessionId, Guid id, CancellationToken ct)
    {
        return Execute(async options => Map(await client.GetPreparedAsync(RequestFor(sessionId, id), options)), ct);
    }

    [HttpPost("present")]
    public Task<IActionResult> Present(Guid sessionId, Guid id, CancellationToken ct)
    {
        return ExecutePrepared(sessionId, id, "bill_presented", client.PresentAsync, ct);
    }

    private Task<IActionResult> ExecutePrepared(
        Guid sessionId,
        Guid id,
        string action,
        Func<BillCheckoutRequest, Grpc.Core.CallOptions, Grpc.Core.AsyncUnaryCall<PreparedBillInfo>> call,
        CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await call(RequestFor(sessionId, id), options);
            var billId = CashierRealtimeExtensions.ParseGuidOrNull(reply.Bill?.BillId);
            await staffRealtimePublisher.PublishCashierAsync(
                reply.Bill?.RestaurantId,
                "billing",
                action,
                ct,
                billId: billId,
                tableSessionId: sessionId);
            if (sessionRealtimePublisher is not null)
            {
                await sessionRealtimePublisher.PublishBillingUpdatedAsync(new TableSessionBillingRealtimeEvent
                {
                    TableSessionId = sessionId,
                    CheckoutId = CashierRealtimeExtensions.ParseGuidOrNull(reply.CheckoutId),
                    BillId = billId,
                    Action = action
                }, ct);
            }

            return Map(reply);
        }, ct);
    }

    private static BillCheckoutRequest RequestFor(Guid sessionId, Guid id)
    {
        return new BillCheckoutRequest
        {
            TableSessionId = sessionId.ToString(),
            CheckoutId = id.ToString()
        };
    }

    private static object Map(PreparedBillInfo value)
    {
        return new
        {
            CheckoutId = Guid.Parse(value.CheckoutId),
            TableSessionId = Guid.Parse(value.TableSessionId),
            value.CheckoutStatus,
            Bill = BillController.Map(value.Bill),
            PreparedByRef = Guid.Parse(value.PreparedByRef),
            PreparedAt = DateTimeOffset.Parse(value.PreparedAt, CultureInfo.InvariantCulture),
            PresentedAt = value.HasPresentedAt
                ? DateTimeOffset.Parse(value.PresentedAt, CultureInfo.InvariantCulture) : (DateTimeOffset?)null
        };
    }
}

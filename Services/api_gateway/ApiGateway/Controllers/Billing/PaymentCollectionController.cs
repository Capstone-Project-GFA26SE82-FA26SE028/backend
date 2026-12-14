using System.Globalization;
using ApiGateway.DTOs.Billing;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Billing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[Route("api/restaurants/{restaurantId:guid}/payment-collections")]
[RequireBearerToken]
public sealed class PaymentCollectionController(
    PaymentCollectionGrpc.PaymentCollectionGrpcClient client,
    IOptions<BillingClientSettings> settings,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null) : BillingControllerBase(settings)
{
    [HttpPost("preview")]
    [ProducesResponseType(typeof(ResponseDTO<CollectionPreviewDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> Preview(Guid restaurantId, [FromBody] CollectionRequest request, CancellationToken ct)
    {
        return Execute(async options => Map(await client.PreviewAsync(Body(restaurantId, request), options)), ct);
    }

    [HttpPost]
    [ProducesResponseType(typeof(ResponseDTO<PaymentCollectionDTO>), StatusCodes.Status201Created)]
    public Task<IActionResult> Create(Guid restaurantId, [FromBody] CollectionRequest request, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.CreateAsync(Body(restaurantId, request), options);
            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.ToString(),
                "billing",
                "collection_created",
                ct,
                billId: TargetBillId(reply));
            return Map(reply);
        }, ct, 201);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentCollectionDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetById(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Execute(async options => Map(await client.GetByIdAsync(Id(restaurantId, id), options)), ct);
    }

    [HttpGet("bills/{billId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public Task<IActionResult> GetByBill(Guid restaurantId, Guid billId, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.GetByBillAsync(new BillCollectionListRequest
            {
                RestaurantId = restaurantId.ToString(),
                BillId = billId.ToString()
            }, options);
            return (object)new
            {
                Collections = reply.Collections.Select(Map).ToArray(),
                Allocations = reply.Allocations.Select(item => new
                {
                    BillLineId = Guid.Parse(item.BillLineId),
                    AllocatedQuantity = Number(item.AllocatedQuantity)
                }).ToArray()
            };
        }, ct);
    }

    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentCollectionDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> Cancel(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.CancelAsync(Id(restaurantId, id), options);
            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.ToString(),
                "billing",
                "collection_cancelled",
                ct,
                billId: TargetBillId(reply));
            return Map(reply);
        }, ct);
    }

    [HttpPost("{id:guid}/payments/cash")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentCollectionDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> PayCash(Guid restaurantId, Guid id, [FromBody] CollectionPaymentDTO request, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.PayCashAsync(PaymentBody(restaurantId, id, request), options);
            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.ToString(),
                "billing",
                "collection_cash_paid",
                ct,
                billId: TargetBillId(reply));
            return Map(reply);
        }, ct);
    }

    [HttpPost("{id:guid}/payments/payos")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentCollectionDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> CreatePayOs(Guid restaurantId, Guid id, [FromBody] CollectionPaymentDTO request, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.CreatePayOsAsync(PaymentBody(restaurantId, id, request), options);
            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.ToString(),
                "billing",
                "collection_payos_created",
                ct,
                billId: TargetBillId(reply));
            return Map(reply);
        }, ct);
    }

    [HttpPost("{id:guid}/reconcile")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentCollectionDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> Reconcile(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.ReconcileAsync(Id(restaurantId, id), options);
            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.ToString(),
                "billing",
                "collection_reconciled",
                ct,
                billId: TargetBillId(reply));
            return Map(reply);
        }, ct);
    }

    [HttpPost("{id:guid}/payments/payos/cancel")]
    [ProducesResponseType(typeof(ResponseDTO<PaymentCollectionDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> CancelQr(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.CancelQrAsync(Id(restaurantId, id), options);
            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.ToString(),
                "billing",
                "collection_payos_cancelled",
                ct,
                billId: TargetBillId(reply));
            return Map(reply);
        }, ct);
    }

    private static Guid? TargetBillId(CollectionInfo reply)
    {
        if (reply.Preview?.HasPayerBillId == true)
        {
            return CashierRealtimeExtensions.ParseGuidOrNull(reply.Preview.PayerBillId);
        }

        return CashierRealtimeExtensions.ParseGuidOrNull(reply.Preview?.Bills.FirstOrDefault()?.BillId);
    }

    private CollectionPaymentCommand PaymentBody(Guid restaurantId, Guid id, CollectionPaymentDTO value)
    {
        var request = new CollectionPaymentCommand
        {
            RestaurantId = restaurantId.ToString(),
            CollectionId = id.ToString(),
            CashShiftId = value.CashShiftId.ToString(),
            IdempotencyKey = Request.Headers["Idempotency-Key"].ToString()
        };
        if (value.CashReceived.HasValue)
        {
            request.CashReceived = value.CashReceived.Value.ToString(CultureInfo.InvariantCulture);
        }

        return request;
    }

    private CollectionDraftRequest Body(Guid restaurantId, CollectionRequest value)
    {
        var request = new CollectionDraftRequest
        {
            RestaurantId = restaurantId.ToString(),
            CashShiftId = value.CashShiftId.ToString(),
            IdempotencyKey = Request.Headers["Idempotency-Key"].ToString()
        };
        if (value.PayerBillId.HasValue)
        {
            request.PayerBillId = value.PayerBillId.Value.ToString();
        }

        request.BillIds.AddRange(value.BillIds.Select(id => id.ToString()));
        request.Items.AddRange(value.Items.Select(item => new CollectionItemSelection
        {
            BillId = item.BillId.ToString(),
            BillLineId = item.BillLineId.ToString(),
            Quantity = item.Quantity.ToString(CultureInfo.InvariantCulture)
        }));
        return request;
    }

    private static CollectionIdRequest Id(Guid restaurantId, Guid id)
    {
        return new CollectionIdRequest
        {
            RestaurantId = restaurantId.ToString(),
            CollectionId = id.ToString()
        };
    }

    private static decimal Number(string text)
    {
        return decimal.Parse(text, CultureInfo.InvariantCulture);
    }

    private static CollectionAmountDTO Map(CollectionMoney value)
    {
        return new CollectionAmountDTO(Number(value.SubTotal), Number(value.DiscountAmount), Number(value.VatAmount),
            Number(value.ServiceAmount), Number(value.TotalAmount));
    }

    private static CollectionPreviewDTO Map(CollectionPreviewInfo value)
    {
        return new CollectionPreviewDTO(Guid.Parse(value.RestaurantId), Guid.Parse(value.CashShiftId),
            value.HasPayerBillId ? Guid.Parse(value.PayerBillId) : null, Map(value.Amount),
            value.Bills.Select(bill => new CollectionBillDTO(Guid.Parse(bill.BillId), bill.BillNumber, Map(bill.Amount),
                Number(bill.RemainingBefore), Number(bill.RemainingAfter), bill.Status)).ToArray());
    }

    private static PaymentCollectionDTO Map(CollectionInfo value)
    {
        return new PaymentCollectionDTO(Guid.Parse(value.PaymentCollectionId), value.Code, value.Status,
            DateTime.Parse(value.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            value.HasPaidAt ? DateTime.Parse(value.PaidAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : null,
            Map(value.Preview), value.Attempts.Select(attempt => new CollectionAttemptDTO(Guid.Parse(attempt.AttemptId),
                attempt.MethodCode, attempt.Status, Number(attempt.Amount),
                attempt.HasCashReceived ? Number(attempt.CashReceived) : null,
                attempt.HasChangeAmount ? Number(attempt.ChangeAmount) : null,
                attempt.HasCheckoutUrl ? attempt.CheckoutUrl : null,
                attempt.HasQrCode ? attempt.QrCode : null,
                attempt.HasReconciliationReason ? attempt.ReconciliationReason : null)).ToArray());
    }
}

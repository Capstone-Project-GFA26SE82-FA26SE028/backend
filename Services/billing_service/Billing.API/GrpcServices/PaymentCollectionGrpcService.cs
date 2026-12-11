using System.Globalization;
using Backend.Contracts.Billing;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Grpc.Core;

namespace Billing.API.GrpcServices;

public sealed class PaymentCollectionGrpcService(IPaymentCollectionService service,
    IPaymentCollectionPaymentService? payments = null)
    : PaymentCollectionGrpc.PaymentCollectionGrpcBase
{
    public override async Task<CollectionPreviewInfo> Preview(CollectionDraftRequest request, ServerCallContext context)
    {
        return Map(await service.Preview(Id(request.RestaurantId), Body(request), context.CancellationToken));
    }

    public override async Task<CollectionInfo> Create(CollectionDraftRequest request, ServerCallContext context)
    {
        return Map(await service.Create(Id(request.RestaurantId), request.IdempotencyKey, Body(request),
            context.CancellationToken));
    }

    public override async Task<CollectionInfo> GetById(CollectionIdRequest request, ServerCallContext context)
    {
        return Map(await service.GetById(Id(request.RestaurantId), Id(request.CollectionId), context.CancellationToken));
    }

    public override async Task<BillCollectionsReply> GetByBill(BillCollectionListRequest request, ServerCallContext context)
    {
        var result = await service.GetByBill(Id(request.RestaurantId), Id(request.BillId), context.CancellationToken);
        var reply = new BillCollectionsReply();
        reply.Collections.AddRange(result.Collections.Select(Map));
        reply.Allocations.AddRange(result.Allocations.Select(item => new SponsoredLineAllocationInfo
        {
            BillLineId = item.BillLineId.ToString(),
            AllocatedQuantity = Money(item.AllocatedQuantity)
        }));
        return reply;
    }

    public override async Task<CollectionInfo> Cancel(CollectionIdRequest request, ServerCallContext context)
    {
        return Map(await service.Cancel(Id(request.RestaurantId), Id(request.CollectionId), context.CancellationToken));
    }

    public override async Task<CollectionInfo> PayCash(CollectionPaymentCommand request, ServerCallContext context)
    {
        return Map(await PaymentService().PayCash(Id(request.RestaurantId), Id(request.CollectionId),
            request.IdempotencyKey, PaymentBody(request), context.CancellationToken));
    }

    public override async Task<CollectionInfo> CreatePayOs(CollectionPaymentCommand request, ServerCallContext context)
    {
        return Map(await PaymentService().CreatePayOs(Id(request.RestaurantId), Id(request.CollectionId),
            request.IdempotencyKey, PaymentBody(request), context.CancellationToken));
    }

    public override async Task<CollectionInfo> Reconcile(CollectionIdRequest request, ServerCallContext context)
    {
        return Map(await PaymentService().Reconcile(Id(request.RestaurantId), Id(request.CollectionId),
            false, context.CancellationToken));
    }

    public override async Task<CollectionInfo> CancelQr(CollectionIdRequest request, ServerCallContext context)
    {
        return Map(await PaymentService().Reconcile(Id(request.RestaurantId), Id(request.CollectionId),
            true, context.CancellationToken));
    }

    private IPaymentCollectionPaymentService PaymentService()
    {
        return payments ?? throw new BillingException(503, "Dịch vụ thu phiếu chưa được cấu hình.");
    }

    private static CollectionPaymentRequest PaymentBody(CollectionPaymentCommand request)
    {
        return new CollectionPaymentRequest
        {
            CashShiftId = Id(request.CashShiftId),
            CashReceived = request.HasCashReceived ? Number(request.CashReceived) : null
        };
    }

    private static PaymentCollectionRequest Body(CollectionDraftRequest request)
    {
        return new PaymentCollectionRequest
        {
            CashShiftId = Id(request.CashShiftId),
            PayerBillId = request.HasPayerBillId ? Id(request.PayerBillId) : null,
            BillIds = request.BillIds.Select(Id).ToList(),
            Items = request.Items.Select(item => new SponsoredItemSelection
            {
                BillId = Id(item.BillId),
                BillLineId = Id(item.BillLineId),
                Quantity = Number(item.Quantity)
            }).ToList()
        };
    }

    private static Guid Id(string text)
    {
        if (!Guid.TryParse(text, out var id) || id == Guid.Empty)
        {
            throw new BillingException(400, "Mã nhà hàng, ca, hóa đơn hoặc dòng món không hợp lệ.");
        }

        return id;
    }

    private static decimal Number(string text)
    {
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            throw new BillingException(400, "Số lượng không hợp lệ.");
        }

        return value;
    }

    private static string Money(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static CollectionMoney Map(CollectionAmount value)
    {
        return new CollectionMoney
        {
            SubTotal = Money(value.SubTotal),
            DiscountAmount = Money(value.DiscountAmount),
            VatAmount = Money(value.VatAmount),
            ServiceAmount = Money(value.ServiceAmount),
            TotalAmount = Money(value.TotalAmount)
        };
    }

    private static CollectionPreviewInfo Map(PaymentCollectionPreview value)
    {
        var reply = new CollectionPreviewInfo
        {
            RestaurantId = value.RestaurantId.ToString(),
            CashShiftId = value.CashShiftId.ToString(),
            Amount = Map(value.Amount)
        };
        if (value.PayerBillId.HasValue)
        {
            reply.PayerBillId = value.PayerBillId.Value.ToString();
        }

        reply.Bills.AddRange(value.Bills.Select(bill => new CollectionBillInfo
        {
            BillId = bill.BillId.ToString(),
            BillNumber = bill.BillNumber,
            Amount = Map(bill.Amount),
            RemainingBefore = Money(bill.RemainingBefore),
            RemainingAfter = Money(bill.RemainingAfter),
            Status = bill.Status
        }));
        return reply;
    }

    private static CollectionInfo Map(PaymentCollectionResult value)
    {
        var reply = new CollectionInfo
        {
            PaymentCollectionId = value.PaymentCollectionId.ToString(),
            Code = value.Code,
            Status = value.Status,
            CreatedAt = value.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
            Preview = Map(value.Preview)
        };
        if (value.PaidAt.HasValue)
        {
            reply.PaidAt = value.PaidAt.Value.ToString("O", CultureInfo.InvariantCulture);
        }

        foreach (var attempt in value.Attempts)
        {
            var item = new CollectionAttemptInfo
            {
                AttemptId = attempt.AttemptId.ToString(),
                MethodCode = attempt.MethodCode,
                Status = attempt.Status,
                Amount = Money(attempt.Amount)
            };
            if (attempt.CashReceived.HasValue)
            {
                item.CashReceived = Money(attempt.CashReceived.Value);
            }

            if (attempt.ChangeAmount.HasValue)
            {
                item.ChangeAmount = Money(attempt.ChangeAmount.Value);
            }

            if (attempt.CheckoutUrl is not null)
            {
                item.CheckoutUrl = attempt.CheckoutUrl;
            }

            if (attempt.QrCode is not null)
            {
                item.QrCode = attempt.QrCode;
            }

            if (attempt.ReconciliationReason is not null)
            {
                item.ReconciliationReason = attempt.ReconciliationReason;
            }

            reply.Attempts.Add(item);
        }

        return reply;
    }
}

using System.Globalization;
using Backend.Contracts.Billing;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Grpc.Core;

namespace Billing.API.GrpcServices;

public sealed class PaymentGrpcService(IPaymentService service) : PaymentGrpc.PaymentGrpcBase
{
    public override async Task<CashPaymentReply> PayCash(PayCashRequest request, ServerCallContext context)
    {
        if (!request.HasCashReceived || !decimal.TryParse(request.CashReceived,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var received))
        {
            throw new BillingException(400, "Vui lòng nhập số tiền nhận được dưới dạng số thập phân dùng dấu chấm phân cách.");
        }

        var result = await service.PayCash(Id(request.BillId), request.IdempotencyKey, new CreateCashPaymentDTO
        {
            CheckoutId = Id(request.CheckoutId),
            CashShiftId = Id(request.CashShiftId),
            CashReceived = received
        }, context.CancellationToken);
        return new CashPaymentReply
        {
            Payment = Map(result.Payment),
            Created = result.Created
        };
    }

    public override async Task<PaymentInfo> GetById(PaymentIdRequest request, ServerCallContext context)
    {
        return Map(await service.GetById(Id(request.PaymentId), context.CancellationToken));
    }

    public override async Task<PaymentListPage> GetAll(PaymentListRequest request, ServerCallContext context)
    {
        var result = await service.GetAll(new PaymentListQueryDTO
        {
            RestaurantId = request.HasRestaurantId ? Id(request.RestaurantId) : null,
            Page = request.Page,
            PageSize = request.PageSize,
            Search = request.HasSearch ? request.Search : null,
            MethodCode = request.HasMethodCode ? request.MethodCode : null,
            Status = request.HasStatus ? request.Status : null,
            From = request.HasFrom ? request.From : null,
            To = request.HasTo ? request.To : null
        }, context.CancellationToken);

        var reply = new PaymentListPage
        {
            TotalCount = result.TotalCount,
            Page = result.Page,
            PageSize = result.PageSize,
            Summary = new PaymentListSummaryInfo
            {
                TotalPaidAmount = result.Summary.TotalPaidAmount.ToString(CultureInfo.InvariantCulture),
                PaidCount = result.Summary.PaidCount,
                CashPaidAmount = result.Summary.CashPaidAmount.ToString(CultureInfo.InvariantCulture),
                BankTransferPaidAmount = result.Summary.BankTransferPaidAmount.ToString(CultureInfo.InvariantCulture),
                PendingAmount = result.Summary.PendingAmount.ToString(CultureInfo.InvariantCulture),
                PendingCount = result.Summary.PendingCount
            }
        };

        foreach (var item in result.Items)
        {
            var entry = new PaymentListItemInfo
            {
                Id = item.Id.ToString(),
                RestaurantId = item.RestaurantId.ToString(),
                Channel = item.Channel,
                TableLabel = item.TableLabel,
                MethodCode = item.MethodCode,
                Status = item.Status,
                RawStatus = item.RawStatus,
                Currency = item.Currency,
                Amount = item.Amount.ToString(CultureInfo.InvariantCulture),
                CreatedAt = item.CreatedAt.ToString("O", CultureInfo.InvariantCulture)
            };
            if (item.BillId.HasValue)
            {
                entry.BillId = item.BillId.Value.ToString();
            }
            if (!string.IsNullOrWhiteSpace(item.BillNumber))
            {
                entry.BillNumber = item.BillNumber;
            }
            if (item.PaidAt.HasValue)
            {
                entry.PaidAt = item.PaidAt.Value.ToString("O", CultureInfo.InvariantCulture);
            }
            if (item.CashierUserRef.HasValue)
            {
                entry.CashierUserRef = item.CashierUserRef.Value.ToString();
            }
            if (!string.IsNullOrWhiteSpace(item.CashierName))
            {
                entry.CashierName = item.CashierName;
            }
            if (!string.IsNullOrWhiteSpace(item.ShiftLabel))
            {
                entry.ShiftLabel = item.ShiftLabel;
            }
            if (!string.IsNullOrWhiteSpace(item.Reference))
            {
                entry.Reference = item.Reference;
            }
            if (item.CashReceived.HasValue)
            {
                entry.CashReceived = item.CashReceived.Value.ToString(CultureInfo.InvariantCulture);
            }
            if (item.ChangeAmount.HasValue)
            {
                entry.ChangeAmount = item.ChangeAmount.Value.ToString(CultureInfo.InvariantCulture);
            }
            if (!string.IsNullOrWhiteSpace(item.Note))
            {
                entry.Note = item.Note;
            }
            reply.Items.Add(entry);
        }

        return reply;
    }

    private static Guid Id(string value)
    {
        if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
        {
            throw new BillingException(400, "Yêu cầu ID hợp lệ.");
        }

        return id;
    }

    private static PaymentInfo Map(PaymentDTO value)
    {
        return new PaymentInfo
        {
            PaymentId = value.PaymentId.ToString(),
            BillId = value.BillId.ToString(),
            BillNumber = value.BillNumber,
            RestaurantId = value.RestaurantId.ToString(),
            CheckoutId = value.CheckoutId.ToString(),
            CashShiftId = value.CashShiftId.ToString(),
            CashRegisterId = value.CashRegisterId.ToString(),
            MethodCode = value.MethodCode,
            Status = value.Status,
            Currency = value.Currency,
            Amount = value.Amount.ToString(CultureInfo.InvariantCulture),
            CashReceived = value.CashReceived.ToString(CultureInfo.InvariantCulture),
            ChangeAmount = value.ChangeAmount.ToString(CultureInfo.InvariantCulture),
            ConfirmedByRef = value.ConfirmedByRef.ToString(),
            PaidAt = value.PaidAt.ToString("O", CultureInfo.InvariantCulture),
            CashMovementId = value.CashMovementId.ToString()
        };
    }
}

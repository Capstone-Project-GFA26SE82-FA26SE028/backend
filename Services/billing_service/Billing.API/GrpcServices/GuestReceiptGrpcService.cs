using System.Globalization;
using Backend.Contracts.Billing;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Grpc.Core;
using Shared.Persistence.RestaurantIsolation;

namespace Billing.API.GrpcServices;

public sealed class GuestReceiptGrpcService(
    IGuestReceiptAccessClient accessClient,
    IGuestReceiptService service,
    RestaurantDataScope scope) : GuestReceiptGrpc.GuestReceiptGrpcBase
{
    public override async Task<GuestReceiptInfo> GetReceipt(GuestReceiptRequest request, ServerCallContext context)
    {
        var sessionId = ParseId(request.TableSessionId, "Mã phiên bàn không hợp lệ.");
        var access = await accessClient.VerifyAsync(sessionId, request.GuestToken, context.CancellationToken);
        scope.Select(access.RestaurantId);
        var receipt = await service.GetReceipt(access, context.CancellationToken);
        return Map(receipt);
    }

    public override async Task<GuestFeedbackAccessReply> CreateFeedbackAccess(GuestFeedbackAccessRequest request, ServerCallContext context)
    {
        var sessionId = ParseId(request.TableSessionId, "Mã phiên bàn không hợp lệ.");
        var orderRef = ParseId(request.OrderRef, "Mã tham chiếu lượt gọi món không hợp lệ.");
        var access = await accessClient.VerifyAsync(sessionId, request.GuestToken, context.CancellationToken);
        scope.Select(access.RestaurantId);
        var created = await service.CreateFeedbackAccess(access, orderRef, context.CancellationToken);
        return new GuestFeedbackAccessReply
        {
            OrderRef = created.OrderRef.ToString(),
            AccessToken = created.AccessToken,
            ExpiresAt = created.ExpiresAt.ToString("O", CultureInfo.InvariantCulture)
        };
    }

    private static Guid ParseId(string value, string message)
    {
        if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
        {
            throw new BillingException(400, message);
        }

        return id;
    }

    private static string Money(decimal value)
    {
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static GuestReceiptInfo Map(GuestReceiptDTO value)
    {
        var reply = new GuestReceiptInfo
        {
            BillId = value.BillId.ToString(),
            BillNumber = value.BillNumber,
            TableSessionId = value.TableSessionId.ToString(),
            RestaurantId = value.RestaurantId.ToString(),
            SessionStatus = value.SessionStatus,
            Status = value.Status,
            Currency = value.Currency,
            SubTotal = Money(value.SubTotal),
            DiscountAmount = Money(value.DiscountAmount),
            VatAmount = Money(value.VatAmount),
            ServiceAmount = Money(value.ServiceAmount),
            TotalAmount = Money(value.TotalAmount),
            AmountPaid = Money(value.AmountPaid),
            PaymentMethod = value.PaymentMethod,
            PaidAt = value.PaidAt.ToString("O", CultureInfo.InvariantCulture)
        };

        reply.PaymentMethods.AddRange(value.PaymentMethods);
        reply.Payments.AddRange(value.Payments.Select(payment => new GuestReceiptPaymentInfo
        {
            PaymentId = payment.PaymentId.ToString(),
            MethodCode = payment.MethodCode,
            Amount = Money(payment.Amount),
            PaidAt = payment.PaidAt.ToString("O", CultureInfo.InvariantCulture)
        }));

        foreach (var item in value.Items)
        {
            var mappedItem = new GuestReceiptItemInfo
            {
                BillLineId = item.BillLineId.ToString(),
                OrderRef = item.OrderRef.ToString(),
                OrderItemRef = item.OrderItemRef.ToString(),
                ItemId = item.ItemId.ToString(),
                Name = item.Name,
                Quantity = Money(item.Quantity),
                UnitPrice = Money(item.UnitPrice),
                LineTotal = Money(item.LineTotal)
            };
            mappedItem.Options.AddRange(item.Options.Select(option => new GuestReceiptOptionInfo
            {
                OptionId = option.OptionId.ToString(),
                Name = option.Name,
                Quantity = option.Quantity,
                ExtraPrice = Money(option.ExtraPrice)
            }));
            reply.Items.Add(mappedItem);
        }

        foreach (var order in value.Orders)
        {
            var mappedOrder = new GuestReceiptOrderInfo
            {
                OrderRef = order.OrderRef.ToString(),
                ItemCount = order.ItemCount,
                HasFeedback = order.HasFeedback
            };
            if (order.FeedbackId.HasValue)
            {
                mappedOrder.FeedbackId = order.FeedbackId.Value.ToString();
            }

            if (order.SubmittedAt.HasValue)
            {
                mappedOrder.SubmittedAt = order.SubmittedAt.Value.ToString("O", CultureInfo.InvariantCulture);
            }

            reply.Orders.Add(mappedOrder);
        }

        return reply;
    }
}

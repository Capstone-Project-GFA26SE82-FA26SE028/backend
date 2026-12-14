using System.Text.Json;
using Billing.BLL.Interfaces;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Extensions.Options;

namespace Billing.BLL.Implements;

public sealed class GuestReceiptService(
    IBillRepository bills,
    IGuestFeedbackClient feedbackClient,
    IOptions<CashPaymentSettings> cashSettings) : IGuestReceiptService
{
    public async Task<GuestReceiptDTO> GetReceipt(GuestReceiptAccessDTO access, CancellationToken ct)
    {
        var (bill, verifiedPayments) = await LoadVerifiedPaidBill(access, ct);
        var items = ExtractItems(bill);
        var orderGroups = items
            .GroupBy(item => item.OrderRef)
            .Select(group => new
            {
                OrderRef = group.Key,
                ItemCount = group.Count()
            })
            .ToArray();

        var orderRefs = orderGroups.Select(group => group.OrderRef).ToArray();
        var statuses = await feedbackClient.GetOrderStatusesAsync(access.RestaurantId, orderRefs, ct);
        var orders = orderGroups.Select(group =>
        {
            if (statuses.TryGetValue(group.OrderRef, out var status))
            {
                return new GuestReceiptOrderDTO(
                    group.OrderRef,
                    group.ItemCount,
                    status.HasFeedback,
                    status.FeedbackId,
                    status.SubmittedAt);
            }

            return new GuestReceiptOrderDTO(group.OrderRef, group.ItemCount, false, null, null);
        }).ToArray();

        var paymentMethods = verifiedPayments
            .Select(payment => payment.MethodCode)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var primaryMethod = paymentMethods.Length == 1 ? paymentMethods[0] : "Mixed";
        var paymentRows = verifiedPayments
            .Select(payment => new GuestReceiptPaymentDTO(
                payment.PaymentId,
                payment.MethodCode,
                payment.Amount,
                AsUtc(payment.PaidAt!.Value)))
            .ToArray();

        return new GuestReceiptDTO(
            BillId: bill.BillId,
            BillNumber: bill.BillNumber,
            TableSessionId: access.TableSessionId,
            RestaurantId: bill.RestaurantId,
            SessionStatus: access.SessionStatus,
            Status: bill.Status,
            Currency: bill.Currency,
            SubTotal: bill.SubTotal,
            DiscountAmount: bill.DiscountAmount,
            VatAmount: bill.VatAmount,
            ServiceAmount: bill.ServiceAmount,
            TotalAmount: bill.TotalAmount,
            AmountPaid: verifiedPayments.Sum(payment => payment.Amount),
            PaymentMethod: primaryMethod,
            PaymentMethods: paymentMethods,
            PaidAt: AsUtc(bill.PaidAt!.Value),
            Payments: paymentRows,
            Items: items,
            Orders: orders);
    }

    public async Task<GuestFeedbackAccessDTO> CreateFeedbackAccess(GuestReceiptAccessDTO access, Guid orderRef, CancellationToken ct)
    {
        if (orderRef == Guid.Empty)
        {
            throw new BillingException(400, "Mã tham chiếu lượt gọi món không hợp lệ.");
        }

        var (bill, _) = await LoadVerifiedPaidBill(access, ct);
        var items = ExtractItems(bill);
        var allowedLineIds = bill.BillLines.Where(line => line.TableSessionRef == access.TableSessionId)
            .Select(line => line.BillLineId).ToHashSet();
        var allowedOrderRefs = items.Where(item => allowedLineIds.Contains(item.BillLineId))
            .Select(item => item.OrderRef).ToHashSet();
        if (!allowedOrderRefs.Contains(orderRef))
        {
            throw new BillingException(403, "Lượt gọi món không thuộc hóa đơn của phiên bàn này.");
        }

        return await feedbackClient.CreateAccessAsync(access.RestaurantId, orderRef, ct);
    }

    private async Task<(Bill Bill, Payment[] VerifiedPayments)> LoadVerifiedPaidBill(GuestReceiptAccessDTO access, CancellationToken ct)
    {
        if (access.TableSessionId == Guid.Empty || access.RestaurantId == Guid.Empty)
        {
            throw new BillingException(400, "Thông tin phiên bàn không hợp lệ.");
        }

        var bill = await bills.GetBySessionForReceiptAsync(access.TableSessionId, ct)
            ?? throw new BillingException(404, "Không tìm thấy hóa đơn cho phiên bàn này.");
        if (bill.RestaurantId != access.RestaurantId
            || bill.BillLines.Count == 0
            || (!bill.PrimarySessionRef.HasValue && bill.BillLines.Any(line => line.TableSessionRef != access.TableSessionId))
            || !bill.BillLines.Any(line => line.TableSessionRef == access.TableSessionId))
        {
            throw new BillingException(403, "Hóa đơn không thuộc phiên bàn đang xem.");
        }

        if (bill.Status != PaymentStatuses.Paid
            || !bill.PaidAt.HasValue
            || bill.Currency != "VND"
            || bill.TotalAmount <= 0
            || decimal.Truncate(bill.TotalAmount) != bill.TotalAmount)
        {
            throw new BillingException(409, "Hóa đơn chưa được xác nhận thanh toán.", "BillNotPaid");
        }

        var cashMethod = cashSettings.Value.MethodCode;
        var blocking = bill.Payments
            .Where(PayOsPaymentRules.IsBlocking)
            .OrderBy(payment => payment.PaidAt)
            .ThenBy(payment => payment.PaymentId)
            .ToArray();

        if (blocking.Length > 0
            && blocking.All(payment => CollectionPaymentVerification.IsVerified(payment, cashMethod))
            && blocking.Sum(payment => payment.Amount) == bill.TotalAmount)
        {
            return (bill, blocking);
        }

        if (blocking.Length == 1
            && blocking[0].CashShift?.CashRegister?.RestaurantId == access.RestaurantId
            && (PayOsPaymentRules.IsVerifiedPaid(blocking[0]) || IsVerifiedCash(blocking[0], cashMethod)))
        {
            return (bill, blocking);
        }

        throw new BillingException(409, "Hóa đơn chưa có thanh toán hợp lệ được xác nhận.", "BillNotPaid");
    }

    private static GuestReceiptItemDTO[] ExtractItems(Bill bill)
    {
        var items = new List<GuestReceiptItemDTO>();
        foreach (var line in bill.BillLines.Where(value => value.Quantity > 0).OrderBy(value => value.OrderItemRef))
        {
            BillItemSnapshot? snapshot;
            try
            {
                snapshot = JsonSerializer.Deserialize<BillItemSnapshot>(line.ItemSnapshot);
            }
            catch (JsonException)
            {
                throw new BillingException(409, "Dữ liệu món trên hóa đơn không hợp lệ.");
            }

            if (snapshot is null || snapshot.OrderId == Guid.Empty)
            {
                throw new BillingException(409, "Dữ liệu lượt gọi món trên hóa đơn chưa đầy đủ.");
            }

            items.Add(new GuestReceiptItemDTO(
                BillLineId: line.BillLineId,
                OrderRef: snapshot.OrderId,
                OrderItemRef: line.OrderItemRef,
                ItemId: snapshot.ItemId,
                Name: snapshot.Name,
                Quantity: line.Quantity,
                UnitPrice: line.UnitPriceSnapshot,
                LineTotal: line.Quantity * line.UnitPriceSnapshot,
                Options: snapshot.Options));
        }

        if (items.Count == 0)
        {
            throw new BillingException(409, "Hóa đơn không có dòng món hợp lệ.");
        }

        return items.ToArray();
    }

    private static bool IsVerifiedCash(Payment payment, string cashMethod)
    {
        return payment.MethodCode == cashMethod
            && payment.Status == PaymentStatuses.Paid
            && payment.VerificationSource == PaymentStatuses.CashierVerification
            && (payment.CashHandover is null || PaymentService.IsConfirmedHandover(payment))
            && payment.ProviderPaymentLinkId is null
            && payment.ProviderOrderCode is null
            && payment.ProviderTransactionId is null
            && payment.Refunds.Count == 0
            && payment.PaidAt == payment.Bill.PaidAt
            && payment.ConfirmedByRef == payment.CashShift.CashierUserRef
            && payment.CashShift.CashierUserRef != Guid.Empty
            && payment.Amount == payment.Bill.TotalAmount
            && payment.CashReceived is decimal received
            && payment.ChangeAmount is decimal change
            && received >= payment.Amount
            && change == received - payment.Amount
            && decimal.Truncate(received) == received
            && payment.CashMovements.Count == 1
            && payment.CashMovements.Any(sale =>
                sale.Type == PaymentStatuses.SaleMovement
                && sale.SignedAmount == payment.Amount
                && sale.CashShiftId == payment.CashShiftId
                && sale.PostedAt == payment.PaidAt);
    }

    private static DateTimeOffset AsUtc(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }
}

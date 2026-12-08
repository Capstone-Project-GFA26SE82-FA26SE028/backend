using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

public sealed partial class BillCheckoutService
{
    public async Task<BillCheckoutDTO> CancelBill(Guid sessionId, Guid id, CancellationToken ct)
    {
        ValidateIds(sessionId, id);
        BillCheckout value;
        try
        {
            value = await BeginBillCancellation(sessionId, id, ct);
        }
        catch (OpenPayOsException open)
        {
            if (payOs is null)
            {
                throw new BillingException(409, "Chưa xác minh được giao dịch PayOS.", "PendingReconciliation");
            }

            try
            {
                await payOs.Cancel(open.PaymentId, ct);
            }
            catch (BillingException error) when (error.StatusCode is 409 or 502 or 503 or 504)
            {
                // Only the persisted provider result can authorize cancellation, never a failed HTTP call.
            }

            payments?.ResetProviderTracking();
            try
            {
                value = await BeginBillCancellation(sessionId, id, ct);
            }
            catch (OpenPayOsException)
            {
                throw new BillingException(409, "Chờ đối soát PayOS. Chưa thể hủy lập hóa đơn.", "PendingReconciliation");
            }
        }

        if (value.ReleasedAt.HasValue)
        {
            return await CancellationResult(Map(value), ct);
        }

        // Keep the Billing reservation until both remote releases succeed. Retry by checkout ID.
        try
        {
            var bill = await bills.GetDetailsAsync(value.BillId!.Value, ct)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
            if (customers is null)
            {
                throw new BillingException(503, "Chưa kết nối dịch vụ khách hàng.");
            }

            await customers.CancelPointsAsync(bill.RestaurantId, bill.BillId, ct);
            await ordering.ReleaseAsync(sessionId, id, ct);
        }
        catch (BillingException error) when (error.StatusCode is 409 or 502 or 503 or 504)
        {
            throw new BillingException(503, "Hóa đơn đang hủy. Thử lại cùng checkout ID để hoàn tất giải phóng phiên.", "CancellationPending");
        }

        // Read the final bill/payment state afresh after crossing service boundaries.
        payments?.ResetProviderTracking();
        var released = await AsReceivingCashier(sessionId, id, async (checkout, _, token) =>
        {
            var bill = await bills.GetForRefreshAsync(checkout.BillId!.Value, token)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
            RequireCancellationNotPaid(bill);
            if (bill.Payments.Any(PayOsPaymentRules.IsBlocking))
            {
                throw new BillingException(409, "Giao d?ch c?n ??i so?t tr??c khi gi?i ph?ng phi?n.", "PendingReconciliation");
            }

            if (bill.Status != "Cancelled" || checkout.Status is not ("ReleasePending" or "Released"))
            {
                throw new BillingException(409, "Trạng thái hủy hóa đơn đã thay đổi.", "ConcurrentChange");
            }

            checkout.Status = "Released";
            checkout.ReleasedAt ??= clock.GetUtcNow().UtcDateTime;
            return Map(checkout);
        }, ct, allowCancellation: true);
        return await CancellationResult(released, ct);
    }

    private async Task<BillCheckoutDTO> CancellationResult(BillCheckoutDTO result, CancellationToken ct)
    {
        result.CanPreview = result.OrderingReopened && await checkouts.GetActiveAsync(result.TableSessionId, ct) is null
            && !await bills.SessionHasBillAsync(result.TableSessionId, ct);
        return result;
    }

    private Task<BillCheckout> BeginBillCancellation(Guid sessionId, Guid id, CancellationToken ct)
    {
        return AsReceivingCashier(sessionId, id, async (checkout, _, token) =>
        {
            if (!checkout.BillId.HasValue || !checkout.PreparedAt.HasValue)
            {
                throw new BillingException(409, "Chưa có hóa đơn được lập để hủy.", "BillNotPrepared");
            }

            var bill = await bills.GetForRefreshAsync(checkout.BillId.Value, token)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
            if (bill.PrimarySessionRef.HasValue || bill.BillLines.Count == 0
                || bill.BillLines.Any(line => line.TableSessionRef != sessionId))
            {
                throw new BillingException(409, "Hóa đơn không thuộc riêng phiên bàn này.", "InvalidBillSnapshot");
            }

            RequireCancellationNotPaid(bill);
            if (bill.Status == "Cancelled" && checkout.Status is "ReleasePending" or "Released")
            {
                return checkout;
            }

            if (bill.Status != "Unpaid")
            {
                throw new BillingException(409, "Hóa đơn đã nhận tiền, không thể hủy lập.", "AlreadyPaid");
            }

            if (collections is not null && (await collections.GetAllocationsAsync([bill.BillId], token)).Count > 0)
            {
                throw new BillingException(409, "Hóa đơn thuộc phiếu trả hộ/gộp. Hủy phiếu chưa thu trước.", "CollectionReserved");
            }

            if (bill.Payments.Any(PayOsPaymentRules.IsPendingCashHandover))
            {
                throw new BillingException(409, "Đang có tiền mặt chờ bàn giao.", "PendingCashHandover");
            }

            var blocking = bill.Payments.Where(PayOsPaymentRules.IsBlocking).ToArray();
            if (blocking.Length == 1 && PayOsPaymentRules.IsPayOs(blocking[0])
                && blocking[0].Status != PayOsStates.ReviewRequired)
            {
                throw new OpenPayOsException(blocking[0].PaymentId);
            }

            if (blocking.Length > 0)
            {
                throw new BillingException(409, "Giao dịch đang xử lý hoặc chờ đối soát.", "PendingReconciliation");
            }

            bill.Status = "Cancelled";
            foreach (var redemption in bill.VoucherRedemptions.Where(item => item.Status == "Reserved"))
            {
                redemption.Status = "Cancelled";
            }

            checkout.Status = "ReleasePending";
            return checkout;
        }, ct, allowPaid: true, allowCancellation: true);
    }

    private static void RequireCancellationNotPaid(Bill bill)
    {
        if (bill.Status == "Paid" || bill.PaidAt.HasValue
            || bill.Payments.Any(payment => payment.Status == "Paid" || payment.PaidAt.HasValue
                || PayOsPaymentRules.IsVerifiedPaid(payment)))
        {
            throw new BillingException(409, "H?a ??n ?? nh?n ti?n, kh?ng th? h?y l?p.", "AlreadyPaid");
        }
    }

}

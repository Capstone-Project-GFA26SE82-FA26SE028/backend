using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

public sealed partial class JointBillService
{
    public async Task<JointBillResult> Print(Guid restaurantId, Guid id, CancellationToken ct)
    {
        var initial = await Find(restaurantId, id, ct);
        await ordering.BindAsync(await Command(initial, true, ct), ct);
        await work.ExecuteInTransactionAsync(async () =>
        {
            await LockOperation(id, ct);
            var group = await Find(restaurantId, id, ct);
            await LockPrimary(group, ct);
            if (group.Status != "Active" || !group.BillId.HasValue)
            {
                throw new BillingException(409, "Hóa đơn chưa sẵn sàng in.", "JointBillNotReady");
            }

            var bill = await bills.GetForRefreshAsync(group.BillId.Value, ct)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
            if (bill.Status is not ("Unpaid" or "Paid"))
            {
                throw new BillingException(409, "Hóa đơn đã hủy.");
            }

            if (group.PrintedAt.HasValue)
            {
                return true;
            }

            if (bill.Payments.Any(payment => PayOsPaymentRules.IsBlocking(payment)
                && !(PayOsPaymentRules.IsPayOs(payment) && payment.Status == PayOsStates.Pending
                    && PayOsPaymentRules.HasIssuedQr(payment) && payment.ExpiredAt > clock.GetUtcNow().UtcDateTime)))
            {
                throw new BillingException(409, "Giao dịch đang chờ đối soát. Chưa thể in phiếu.", "PendingReconciliation");
            }

            var now = clock.GetUtcNow().UtcDateTime;
            group.PrintedAt = now;
            bill.PrebillPrintedAt = now;
            bill.ReceiptPrints.Add(new ReceiptPrint
            {
                ReceiptPrintId = Guid.NewGuid(),
                BillId = bill.BillId,
                Type = bill.Status == "Paid" ? "Final" : "Prebill",
                CopyNumber = bill.ReceiptPrints.Count + 1,
                PrintedByRef = await RequireCashier(restaurantId, group.CashShiftId, ct),
                PrintedAt = now
            });
            foreach (var checkout in await repository.GetCheckoutsAsync(id, ct))
            {
                if (checkout.Status != "Paid")
                {
                    checkout.Status = "Presented";
                }

                checkout.PresentedAt ??= now;
            }

            return true;
        }, ct);
        return await GetById(restaurantId, id, ct);
    }

    public async Task<JointBillResult> Recall(Guid restaurantId, Guid id, CancellationToken ct)
    {
        await EnsureZero(restaurantId, id, ct);
        await work.ExecuteInTransactionAsync(async () =>
        {
            await LockOperation(id, ct);
            var group = await Find(restaurantId, id, ct);
            await LockPrimary(group, ct);
            var bill = await EditableBill(group, ct);
            await RequireNoCollectionAsync(bill, ct);
            RequireNoPayment(bill);
            group.PrintedAt = null;
            bill.PrebillPrintedAt = null;
            foreach (var checkout in await repository.GetCheckoutsAsync(id, ct))
            {
                checkout.Status = "Prepared";
                checkout.PresentedAt = null;
            }

            return true;
        }, ct);
        return await GetById(restaurantId, id, ct);
    }

    public async Task<JointBillResult> Cancel(Guid restaurantId, Guid id, CancellationToken ct)
    {
        var initial = await Find(restaurantId, id, ct);
        if (initial.Status == "Cancelled")
        {
            return await GetById(restaurantId, id, ct);
        }

        await EnsureZero(restaurantId, id, ct);
        var group = await work.ExecuteInTransactionAsync(async () =>
        {
            await LockOperation(id, ct);
            var value = await Find(restaurantId, id, ct);
            await LockPrimary(value, ct);
            if (value.Status == "Cancelled")
            {
                return value;
            }

            if (value.BillId.HasValue)
            {
                var bill = await bills.GetForRefreshAsync(value.BillId.Value, ct)
                    ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
                if (bill.Status != "Cancelled")
                {
                    if (bill.Status != "Unpaid" || bill.PaidAt.HasValue)
                    {
                        throw new BillingException(409, "Đã nhận tiền, không thể hủy hóa đơn.", "AlreadyPaid");
                    }

                    await RequireNoCollectionAsync(bill, ct);
                    RequireNoPayment(bill);
                    bill.Status = "Cancelled";
                    foreach (var redemption in bill.VoucherRedemptions.Where(item => item.Status == "Reserved"))
                    {
                        redemption.Status = "Cancelled";
                    }
                }
            }

            value.Status = "Cancelling";
            foreach (var checkout in await repository.GetCheckoutsAsync(id, ct))
            {
                checkout.Status = "ReleasePending";
            }

            return value;
        }, ct);
        if (group.Status == "Cancelled")
        {
            return await GetById(restaurantId, id, ct);
        }

        // Release is atomic in Ordering; a failed network call leaves a durable Cancelling
        // operation and keeps every Billing reservation until this same action is retried.
        await ordering.ReleaseAsync(await Command(group, false, ct), ct);
        if (group.BillId.HasValue)
        {
            await customers.CancelPointsAsync(restaurantId, group.BillId.Value, ct);
        }

        await work.ExecuteInTransactionAsync(async () =>
        {
            await LockOperation(id, ct);
            var current = await Find(restaurantId, id, ct);
            await LockPrimary(current, ct);
            foreach (var checkout in await repository.GetCheckoutsAsync(id, ct))
            {
                checkout.Status = "Released";
                checkout.ReleasedAt ??= clock.GetUtcNow().UtcDateTime;
            }

            current.Status = "Cancelled";
            current.CancelledAt ??= clock.GetUtcNow().UtcDateTime;
            return true;
        }, ct);
        return await GetById(restaurantId, id, ct);
    }

    private async Task EnsureZero(Guid restaurantId, Guid id, CancellationToken ct)
    {
        var group = await Find(restaurantId, id, ct);
        if (!group.BillId.HasValue)
        {
            return;
        }

        var bill = await bills.GetDetailsAsync(group.BillId.Value, ct)
            ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
        if (bill.Status == "Paid" || bill.PaidAt.HasValue || bill.Payments.Any(PayOsPaymentRules.IsVerifiedPaid))
        {
            throw new BillingException(409, "Hóa đơn đã nhận tiền, không thể thu hồi hoặc hủy.", "AlreadyPaid");
        }

        await RequireNoCollectionAsync(bill, ct);
        if (bill.Payments.Any(PayOsPaymentRules.IsPendingCashHandover))
        {
            throw new BillingException(409, "Đang có tiền mặt chờ bàn giao.", "PendingCashHandover");
        }

        foreach (var payment in bill.Payments.Where(PayOsPaymentRules.IsBlocking))
        {
            if (!PayOsPaymentRules.IsPayOs(payment))
            {
                throw new BillingException(409, "Có giao dịch đang xử lý. Cần đối soát trước.", "PendingReconciliation");
            }

            try
            {
                await payOs.Cancel(payment.PaymentId, ct);
            }
            catch (BillingException error) when (error.StatusCode is 409 or 502 or 503 or 504)
            {
                // Never infer zero received money from a failed provider request.
            }
        }

        payments.ResetProviderTracking();
    }

    private async Task<Bill> EditableBill(JointBill group, CancellationToken ct)
    {
        if (group.Status != "Active" || !group.BillId.HasValue)
        {
            throw new BillingException(409, "Hóa đơn chưa sẵn sàng hoặc đang hủy.", "JointBillNotReady");
        }

        var bill = await bills.GetForRefreshAsync(group.BillId.Value, ct)
            ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
        if (bill.Status != "Unpaid" || bill.PaidAt.HasValue)
        {
            throw new BillingException(409, "Hóa đơn đã thanh toán hoặc đã hủy.", "AlreadyPaid");
        }

        return bill;
    }

    private async Task RequireNoCollectionAsync(Bill bill, CancellationToken ct)
    {
        if (collections is not null && (await collections.GetAllocationsAsync([bill.BillId], ct)).Count > 0)
        {
            throw new BillingException(409, "Hóa đơn thuộc phiếu trả hộ/gộp. Hủy phiếu chưa thu trước.", "CollectionReserved");
        }
    }

    private static void RequireNoPayment(Bill bill)
    {
        if (bill.Payments.Any(value => value.Status == "Paid" || value.PaidAt.HasValue))
        {
            throw new BillingException(409, "Đã nhận tiền, không được cập nhật hóa đơn.", "AlreadyPaid");
        }

        if (bill.Payments.Any(PayOsPaymentRules.IsPendingCashHandover))
        {
            throw new BillingException(409, "Đang có tiền mặt chờ bàn giao.", "PendingCashHandover");
        }

        if (bill.Payments.Any(PayOsPaymentRules.IsBlocking))
        {
            throw new BillingException(409, "Chưa xác minh QR đã đóng và chưa nhận tiền.", "PendingReconciliation");
        }
    }
}

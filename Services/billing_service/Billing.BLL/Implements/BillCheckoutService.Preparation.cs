using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;
using Shared.Common.Billing;

namespace Billing.BLL.Implements;

public sealed partial class BillCheckoutService
{
    private static readonly string EmptySourceHash = CheckoutHash.Compute([]);

    public async Task<PreparedBillDTO> PrepareAtCounter(Guid sessionId, Guid id, CancellationToken ct)
    {
        ValidateIds(sessionId, id);
        var snapshot = await source.GetBySessionAsync(sessionId, ct);
        var actor = await access.GetCurrentScopeAsync(snapshot.RestaurantId, ct);
        if (actor.UserId == Guid.Empty || actor.IsAdministrator
            || !roles.Value.CashierRoleIds.Contains(actor.RoleId, StringComparer.Ordinal)
            || !actor.RestaurantIds.Contains(snapshot.RestaurantId))
        {
            throw new BillingException(403, "Chỉ thu ngân được phân công mới được chốt hóa đơn tại quầy.");
        }

        await ordering.VerifyAsync(sessionId, string.Empty, ct);
        var preparation = await InSession(sessionId, async () =>
        {
            var register = await DefaultCashRegister.LockAsync(registers, snapshot.RestaurantId, ct);
            var open = await shifts.GetUnclosedAsync(register.CashRegisterId, ct);
            if (open.Count != 1 || open[0].Status != CashShiftStatuses.Active || open[0].CashierUserRef != actor.UserId)
            {
                throw new BillingException(403, "Thu ngân cần đứng ca tại quầy để chốt hóa đơn.");
            }

            var existing = await checkouts.GetActiveAsync(sessionId, ct);
            if (existing?.JointBillId is not null)
            {
                throw new BillingException(409, "Phiên thuộc hóa đơn chung.", "JointBillReserved");
            }

            if (existing is not null)
            {
                if (IsEmptyFrozenCandidate(existing)
                    && (!existing.CashRegisterId.HasValue || existing.CashRegisterId == register.CashRegisterId))
                {
                    return (CheckoutId: existing.CheckoutId, ReleaseStuck: true);
                }

                RequireRouted(existing);
                if (existing.CashRegisterId != register.CashRegisterId)
                {
                    throw new BillingException(409, "Yêu cầu thanh toán đang thuộc quầy khác.");
                }

                return (CheckoutId: existing.CheckoutId, ReleaseStuck: false);
            }

            var latestSnapshot = await source.GetBySessionAsync(sessionId, ct);
            if (latestSnapshot.Items.Count == 0)
            {
                var message = latestSnapshot.PendingOrderCount > 0
                    ? "Phiên bàn còn đơn chờ xác nhận và chưa có món hợp lệ để tính hóa đơn."
                    : "Không có món nào đã xác nhận và chưa bị hủy để tính hóa đơn.";
                throw new BillingException(409, message, "NoBillableItems");
            }

            if (await checkouts.GetByIdAsync(id, ct) is not null
                || await checkouts.HasPaymentOrFinalBillAsync(sessionId, ct, PayOsPaymentRules.BlockingExpression))
            {
                throw new BillingException(409, "Phiên đã có thanh toán hoặc mã yêu cầu đang được sử dụng.");
            }

            var now = clock.GetUtcNow().UtcDateTime;
            checkouts.Add(new BillCheckout
            {
                CheckoutId = id,
                TableSessionRef = sessionId,
                CashRegisterId = register.CashRegisterId,
                CreatedAt = now,
                SubmittedAt = now,
                Status = "Submitted"
            });
            return (CheckoutId: id, ReleaseStuck: false);
        }, ct);

        if (preparation.ReleaseStuck)
        {
            if (await TryReleaseEmptyCheckoutAsync(sessionId, preparation.CheckoutId, ct))
            {
                throw new BillingException(409, "Không có món nào đã xác nhận và chưa bị hủy để tính hóa đơn. Đã mở khóa gọi món cho phiên bàn.", "NoBillableItems");
            }
        }

        return await Prepare(sessionId, preparation.CheckoutId, ct);
    }

    public async Task<PreparedBillDTO> PresentAtCounter(Guid sessionId, Guid id, CancellationToken ct)
    {
        ValidateIds(sessionId, id);
        var prepared = await AsReceivingCashier(sessionId, id, async (checkout, _, token) =>
        {
            if (checkout.Status == PaymentStatuses.Paid)
            {
                var paid = await ReadPaidPayOsBill(checkout, token);
                checkout.PresentedAt ??= clock.GetUtcNow().UtcDateTime;
                return MapPrepared(checkout, paid.Bill);
            }

            var result = await ReadPrepared(checkout, token);
            if (checkout.PresentedAt.HasValue)
            {
                return result;
            }

            var bill = await bills.GetForRefreshAsync(result.Bill.BillId, token)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
            if (!bill.Payments.Any(payment => PayOsPaymentRules.BelongsToCheckout(payment, id)
                && PayOsPaymentRules.HasIssuedQr(payment) && payment.Status == PayOsStates.Pending
                && payment.ProviderTransactionId is null && payment.ExpiredAt > clock.GetUtcNow().UtcDateTime))
            {
                throw new BillingException(409, "Cần tạo QR PayOS còn hiệu lực trước khi giao hóa đơn.");
            }

            checkout.PresentedAt ??= clock.GetUtcNow().UtcDateTime;
            checkout.Status = "Presented";
            return MapPrepared(checkout, result.Bill);
        }, ct, allowPaid: true);
        if (prepared.CheckoutStatus == PaymentStatuses.Paid)
        {
            await closure.TryCloseAsync(prepared.Bill.RestaurantId, sessionId, ct);
        }

        return prepared;
    }

    public async Task<PreparedBillDTO> Recall(Guid sessionId, Guid id, CancellationToken ct)
    {
        ValidateIds(sessionId, id);
        try
        {
            return await RecallCore(sessionId, id, ct);
        }
        catch (OpenPayOsException open)
        {
            if (payOs is not null)
            {
                try
                {
                    await payOs.Cancel(open.PaymentId, ct);
                }
                catch (BillingException error) when (error.StatusCode is 403 or 409 or 502 or 503 or 504)
                {
                    // Resolve from the latest persisted state below after an uncertain or rejected cancel.
                }

                payments?.ResetProviderTracking();
                try
                {
                    return await RecallCore(sessionId, id, ct);
                }
                catch (OpenPayOsException)
                {
                    // A verified zero terminal state is required before recalling the presented bill.
                }
            }

            throw new BillingException(409, "Chờ đối soát PayOS. Chưa thể thu hồi phiếu.", "PendingReconciliation");
        }
    }

    private Task<PreparedBillDTO> RecallCore(Guid sessionId, Guid id, CancellationToken ct)
    {
        return AsReceivingCashier(sessionId, id, async (checkout, _, token) =>
        {
            if (checkout.Status == PaymentStatuses.Paid)
            {
                throw new BillingException(409, "Hóa đơn đã được thanh toán, không thể thu hồi phiếu.", "AlreadyPaid");
            }

            if (checkout.Status is not ("Presented" or "Prepared") || !PayOsPaymentRules.HasPreparedBill(checkout))
            {
                throw new BillingException(409, "Hóa đơn chưa ở trạng thái chờ giao phiếu hoặc đã giao phiếu để thu hồi.");
            }

            var bill = await bills.GetForRefreshAsync(checkout.BillId!.Value, token)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn của yêu cầu.");
            if (bill.BillLines.Count == 0 || bill.BillLines.Any(line => line.TableSessionRef != checkout.TableSessionRef)
                || PayOsPaymentService.Hash(bill) != checkout.SourceHash)
            {
                throw new BillingException(409, "Hóa đơn đã lưu không khớp với bản chụp món.");
            }

            if (bill.Status != "Unpaid" || bill.PaidAt.HasValue
                || bill.Payments.Any(payment => payment.Status == PaymentStatuses.Paid
                    || payment.PaidAt.HasValue || PayOsPaymentRules.IsVerifiedPaid(payment)))
            {
                throw new BillingException(409, "Hóa đơn đã ghi nhận thanh toán, không thể thu hồi phiếu.", "AlreadyPaid");
            }

            if (collections is not null && (await collections.GetAllocationsAsync([bill.BillId], token)).Count > 0)
            {
                throw new BillingException(409, "Hóa đơn đang thuộc phiếu trả hộ/gộp. Hủy phiếu chưa thu trước khi thu hồi.", "CollectionReserved");
            }

            if (bill.Payments.Any(PayOsPaymentRules.IsPendingCashHandover))
            {
                throw new BillingException(409, "Hóa đơn đang có khoản tiền mặt phục vụ chờ bàn giao, chưa thể thu hồi phiếu.", "PendingCashHandover");
            }

            var payOsAttempts = bill.Payments.Where(PayOsPaymentRules.IsPayOs).ToArray();
            var outstandingPayOs = payOsAttempts.Where(PayOsPaymentRules.IsBlocking).ToArray();
            if (outstandingPayOs.Length > 1)
            {
                throw new BillingException(409, "Chờ đối soát các giao dịch PayOS của hóa đơn, chưa thể thu hồi phiếu.", "PendingReconciliation");
            }

            if (outstandingPayOs.Length == 1)
            {
                if (outstandingPayOs[0].Status == PayOsStates.ReviewRequired)
                {
                    throw new BillingException(409, "Chờ đối soát PayOS. Chưa thể thu hồi phiếu.", "PendingReconciliation");
                }

                throw new OpenPayOsException(outstandingPayOs[0].PaymentId);
            }

            if (bill.Payments.Any(payment => !PayOsPaymentRules.IsPayOs(payment) && PayOsPaymentRules.IsBlocking(payment)))
            {
                throw new BillingException(409, "Hóa đơn đang có giao dịch chưa hoàn tất hoặc chờ đối soát, chưa thể thu hồi phiếu.", "PendingReconciliation");
            }

            checkout.Status = "Prepared";
            checkout.PresentedAt = null;
            return MapPrepared(checkout, BillService.Map(bill));
        }, ct, allowPaid: true);
    }

    private sealed class OpenPayOsException(Guid paymentId) : Exception
    {
        public Guid PaymentId { get; } = paymentId;
    }

    public async Task<PreparedBillDTO> Prepare(Guid sessionId, Guid id, CancellationToken ct)
    {
        ValidateIds(sessionId, id);
        var prepared = await AsReceivingCashier(sessionId, id, ReadIfPrepared, ct);
        if (prepared is not null)
        {
            return prepared;
        }

        var remote = await ordering.BeginAsync(sessionId, id, string.Empty, ct);
        prepared = await AsReceivingCashier(sessionId, id, async (current, _, token) =>
        {
            if (current.PreparedAt.HasValue)
            {
                return await ReadPrepared(current, token);
            }

            if (remote.Status is not ("Frozen" or "WaitingConfirmation"))
            {
                throw new BillingException(409, "Lượt khóa gọi món không còn hiệu lực.");
            }

            if (current.Status == "Frozen" && (remote.Status != "Frozen" || current.SourceHash != remote.SourceHash))
            {
                throw new BillingException(409, "Bản chụp món đã khóa không nhất quán.");
            }

            current.Status = remote.Status;
            current.SourceHash = remote.SourceHash;
            return null;
        }, ct);
        if (prepared is not null)
        {
            return prepared;
        }

        var hash = remote.SourceHash;
        if (remote.Status != "Frozen" || string.IsNullOrWhiteSpace(hash))
        {
            throw new BillingException(409, "Phiên bàn còn đơn chờ xác nhận. Hãy xử lý đơn và chốt lại cùng yêu cầu.");
        }

        BillDTO bill;
        try
        {
            bill = await BuildBill(sessionId, id, ct);
        }
        catch (BillingException error) when (error.StatusCode == 409)
        {
            prepared = await AsReceivingCashier(sessionId, id, ReadIfPrepared, ct);
            if (prepared is not null)
            {
                return prepared;
            }

            if (await TryReleaseEmptyCheckoutAsync(sessionId, id, ct))
            {
                throw new BillingException(409, "Không có món nào đã xác nhận và chưa bị hủy để tính hóa đơn. Đã mở khóa gọi món cho phiên bàn.", "NoBillableItems");
            }

            throw;
        }

        if (BillHash(bill) != hash)
        {
            throw new BillingException(409, "Số tiền hóa đơn không khớp với tập món đã khóa.");
        }

        await ordering.BindAsync(sessionId, id, bill.BillId, hash, ct);
        return await AsReceivingCashier(sessionId, id, async (current, cashier, token) =>
        {
            if (current.PreparedAt.HasValue)
            {
                return await ReadPrepared(current, token);
            }

            if (current.Status != "Frozen" || current.SourceHash != hash)
            {
                throw new BillingException(409, "Yêu cầu đã thay đổi trong khi chốt hóa đơn. Hãy kiểm tra lại.");
            }

            var stored = await ReadUnpaidBill(bill.BillId, sessionId, token);
            if (BillHash(stored) != hash)
            {
                throw new BillingException(409, "Hóa đơn đã thay đổi trong khi chốt.");
            }

            current.BillId = stored.BillId;
            current.PreparedByRef = cashier;
            current.PreparedAt = clock.GetUtcNow().UtcDateTime;
            current.Status = "Prepared";
            return MapPrepared(current, stored);
        }, ct);
    }

    public Task<PreparedBillDTO> GetPrepared(Guid sessionId, Guid id, CancellationToken ct)
    {
        return ForResponsibleWaiter(sessionId, id, present: false, ct);
    }

    public Task<PreparedBillDTO> Present(Guid sessionId, Guid id, CancellationToken ct)
    {
        return ForResponsibleWaiter(sessionId, id, present: true, ct);
    }

    private async Task<PreparedBillDTO> ForResponsibleWaiter(Guid sessionId, Guid id, bool present, CancellationToken ct)
    {
        ValidateIds(sessionId, id);
        var restaurantId = present
            ? await reviews.GetResultRestaurantAsync(sessionId, id, ct)
            : (await reviews.GetReviewAsync(sessionId, id, ct)).RestaurantId;
        var prepared = await InSession(sessionId, async () =>
        {
            var current = await Find(sessionId, id, ct);
            PreparedBillDTO result;
            if (current.Status == PaymentStatuses.Paid)
            {
                result = await ReadPaidPayOsBill(current, ct);
            }
            else
            {
                RequireRouted(current);
                result = await ReadPrepared(current, ct);
            }

            if (result.Bill.RestaurantId != restaurantId)
            {
                throw new BillingException(403, "Hóa đơn không thuộc nhà hàng của yêu cầu thanh toán.");
            }

            if (!present || current.PresentedAt.HasValue)
            {
                return result;
            }

            current.PresentedAt = clock.GetUtcNow().UtcDateTime;
            if (current.Status == "Prepared")
            {
                current.Status = "Presented";
            }

            return MapPrepared(current, result.Bill);
        }, ct);
        if (present && prepared.CheckoutStatus == PaymentStatuses.Paid)
        {
            await closure.TryCloseAsync(restaurantId, sessionId, ct);
        }

        return prepared;
    }

    private async Task<PreparedBillDTO> ReadPaidPayOsBill(BillCheckout checkout, CancellationToken ct)
    {
        if (!PayOsPaymentRules.HasPreparedBill(checkout))
        {
            throw new BillingException(409, "Thu ngân chưa chốt hóa đơn cho yêu cầu này.");
        }

        var bill = await bills.GetForRefreshAsync(checkout.BillId!.Value, ct);
        if (bill is null || bill.BillLines.Count == 0 || bill.BillLines.Any(line => line.TableSessionRef != checkout.TableSessionRef)
            || PayOsPaymentService.Hash(bill) != checkout.SourceHash)
        {
            throw new BillingException(409, "Hóa đơn đã lưu không khớp với bản chụp món.");
        }

        var blocking = bill.Payments.Where(PayOsPaymentRules.IsBlocking).ToArray();
        if (blocking.Length != 1 || !PayOsPaymentRules.BelongsToCheckout(blocking[0], checkout.CheckoutId)
            || !PayOsPaymentRules.IsVerifiedPaid(blocking[0]))
        {
            throw new BillingException(409, "Hóa đơn không còn chưa thanh toán.");
        }

        return MapPrepared(checkout, BillService.Map(bill));
    }

    private async Task<T> AsReceivingCashier<T>(Guid sessionId, Guid id,
        Func<BillCheckout, Guid, CancellationToken, Task<T>> action, CancellationToken ct, bool allowPaid = false, bool allowCancellation = false)
    {
        var actor = await access.GetCurrentScopeAsync(null, ct);
        if (actor.UserId == Guid.Empty || actor.IsAdministrator
            || !roles.Value.CashierRoleIds.Contains(actor.RoleId, StringComparer.Ordinal))
        {
            throw new BillingException(403, "Chỉ thu ngân đang đứng ca mới được chốt hóa đơn tại quầy.");
        }

        return await InSession(sessionId, async () =>
        {
            var current = await Find(sessionId, id, ct);
            if (current.JointBillId.HasValue)
            {
                throw new BillingException(409, "Thao tác qua API hóa đơn chung.", "JointBillReserved");
            }

            if (!(allowCancellation && current.BillId.HasValue && current.Status is "ReleasePending" or "Released")
                && !(allowPaid && current.Status == PaymentStatuses.Paid && PayOsPaymentRules.HasPreparedBill(current)))
            {
                RequireRouted(current);
            }

            var register = await registers.LockByIdAsync(current.CashRegisterId!.Value, ct)
                ?? throw new BillingException(409, "Quầy thu ngân của yêu cầu không còn khả dụng.");
            var verified = await access.GetCurrentScopeAsync(register.RestaurantId, ct);
            if (verified.UserId != actor.UserId || verified.IsAdministrator
                || !roles.Value.CashierRoleIds.Contains(verified.RoleId, StringComparer.Ordinal)
                || !verified.RestaurantIds.Contains(register.RestaurantId))
            {
                throw new BillingException(403, "Thu ngân không còn được phân công tại nhà hàng của quầy.");
            }

            var unclosed = await shifts.GetUnclosedAsync(register.CashRegisterId, ct);
            if (unclosed.Count != 1 || unclosed[0].Status != CashShiftStatuses.Active
                || unclosed[0].CashierUserRef != actor.UserId)
            {
                throw new BillingException(403, "Yêu cầu ca thu ngân của chính bạn đang hoạt động tại quầy.");
            }

            return await action(current, actor.UserId, ct);
        }, ct);
    }

    private static void RequireRouted(BillCheckout checkout)
    {
        if (!checkout.SubmittedAt.HasValue || !checkout.CashRegisterId.HasValue || checkout.ReleasedAt.HasValue
            || checkout.Status is not ("Submitted" or "WaitingConfirmation" or "Frozen" or "Prepared" or "Presented"))
        {
            throw new BillingException(409, "Yêu cầu chưa được chuyển quầy hoặc không còn hiệu lực.");
        }
    }

    private async Task<PreparedBillDTO?> ReadIfPrepared(BillCheckout checkout, Guid _, CancellationToken ct)
    {
        return checkout.PreparedAt.HasValue ? await ReadPrepared(checkout, ct) : null;
    }

    private async Task<PreparedBillDTO> ReadPrepared(BillCheckout checkout, CancellationToken ct)
    {
        if (checkout.Status is not ("Prepared" or "Presented") || !checkout.BillId.HasValue
            || !checkout.PreparedAt.HasValue || !checkout.PreparedByRef.HasValue)
        {
            throw new BillingException(409, "Thu ngân chưa chốt hóa đơn cho yêu cầu này.");
        }

        var bill = await ReadUnpaidBill(checkout.BillId.Value, checkout.TableSessionRef, ct);
        if (BillHash(bill) != checkout.SourceHash)
        {
            throw new BillingException(409, "Hóa đơn đã lưu không khớp với bản chụp món.");
        }

        return MapPrepared(checkout, bill);
    }

    private async Task<BillDTO> ReadUnpaidBill(Guid billId, Guid sessionId, CancellationToken ct)
    {
        var stored = await bills.GetDetailsAsync(billId, ct)
            ?? throw new BillingException(404, "Không tìm thấy hóa đơn của yêu cầu.");
        if (stored.Status != "Unpaid" || stored.PaidAt.HasValue || stored.BillLines.Count == 0
            || stored.BillLines.Any(line => line.TableSessionRef != sessionId))
        {
            throw new BillingException(409, "Hóa đơn không còn chưa thanh toán hoặc không khớp với phiên bàn.");
        }

        return BillService.Map(stored);
    }

    private static PreparedBillDTO MapPrepared(BillCheckout checkout, BillDTO bill)
    {
        return new PreparedBillDTO(checkout.CheckoutId, checkout.TableSessionRef, checkout.Status, bill,
            checkout.PreparedByRef!.Value, AsUtc(checkout.PreparedAt!.Value),
            checkout.PresentedAt is DateTime presented ? AsUtc(presented) : null);
    }

    private static bool IsEmptyFrozenCandidate(BillCheckout checkout)
    {
        return !checkout.ReleasedAt.HasValue
            && !checkout.PreparedAt.HasValue
            && !checkout.BillId.HasValue
            && ((checkout.Status == "Frozen" && checkout.SourceHash == EmptySourceHash)
                || (checkout.Status == "ReleasePending" && (checkout.SourceHash is null || checkout.SourceHash == EmptySourceHash)));
    }

    private async Task<bool> TryReleaseEmptyCheckoutAsync(Guid sessionId, Guid checkoutId, CancellationToken ct)
    {
        var latest = await source.GetBySessionAsync(sessionId, ct);
        if (latest.Items.Count > 0)
        {
            return false;
        }

        var marked = await InSession(sessionId, async () =>
        {
            var current = await checkouts.GetByIdAsync(checkoutId, ct);
            if (current is null || current.TableSessionRef != sessionId || current.ReleasedAt.HasValue)
            {
                return false;
            }

            if (!IsEmptyFrozenCandidate(current))
            {
                return false;
            }

            if (await bills.SessionHasBillAsync(sessionId, ct)
                || await checkouts.HasPaymentOrFinalBillAsync(sessionId, ct, PayOsPaymentRules.BlockingExpression))
            {
                return false;
            }

            current.Status = "ReleasePending";
            return true;
        }, ct);

        if (!marked)
        {
            return false;
        }

        await ordering.ReleaseAsync(sessionId, checkoutId, ct);

        await InSession(sessionId, async () =>
        {
            var current = await Find(sessionId, checkoutId, ct);
            current.Status = "Released";
            current.ReleasedAt ??= clock.GetUtcNow().UtcDateTime;
            return true;
        }, ct);

        return true;
    }

    private static DateTimeOffset AsUtc(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }
}

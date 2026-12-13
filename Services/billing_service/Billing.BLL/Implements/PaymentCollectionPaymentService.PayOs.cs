using System.Globalization;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

public sealed partial class PaymentCollectionPaymentService
{
    public async Task<PaymentCollectionResult> CreatePayOs(Guid restaurantId, Guid id, string key,
        CollectionPaymentRequest request, CancellationToken ct)
    {
        key = Key(key);
        if (request.CashReceived.HasValue)
        {
            throw new BillingException(400, "Tạo QR không nhận trường tiền mặt.");
        }

        collections.ResetTracking();
        var attempt = await work.ExecuteInTransactionAsync(async () =>
        {
            var value = await Lock(restaurantId, id, ct);
            var actor = await Cashier(restaurantId, request.CashShiftId, ct, false);
            var existing = await ExistingAttempt(value, key, request, PayOsStates.Method, actor, ct);
            if (existing is not null)
            {
                return existing;
            }

            RequireDraft(value);
            if (!payOs.Value.Enabled)
            {
                throw new BillingException(409, "Cổng PayOS đang bị tắt. Vui lòng cấu hình và bật PayOS trên máy chủ.");
            }

            provider.EnsureCanCreate();
            await LockSessions(value, ct);
            await Cashier(restaurantId, request.CashShiftId, ct, true);
            var locked = await LockBills(value, ct);
            await RequireMethod(PayOsStates.Method, ct);
            foreach (var bill in locked.Values.Where(bill => !IsSplit(bill)))
            {
                await Checkout(bill, request.CashShiftId, ct);
            }

            var created = Attempt(value, key, request.CashShiftId, actor, PayOsStates.Method);
            created.ProviderOrderCode = long.Parse(await payments.AllocateOrderCodeAsync(ct), CultureInfo.InvariantCulture);
            created.ExpiresAt = clock.GetUtcNow().AddMinutes(payOs.Value.LinkLifetimeMinutes).UtcDateTime;
            return created;
        }, ct);

        PayOsProviderResult? createResult = null;
        if (attempt.Status is "Creating" or "Unknown")
        {
            try
            {
                createResult = await provider.CreateAsync(new PayOsCreateCommand(attempt.ProviderOrderCode!.Value, (long)attempt.Amount,
                    attempt.ProviderOrderCode.Value.ToString(CultureInfo.InvariantCulture)[^9..],
                    new DateTimeOffset(DateTime.SpecifyKind(attempt.ExpiresAt!.Value, DateTimeKind.Utc))), ct);
            }
            catch (PayOsClientException)
            {
                // Query the retained order code before concluding whether the provider created the link.
            }
        }

        return await Synchronize(restaurantId, id, attempt.PaymentCollectionAttemptId, false, ct, createResult);
    }

    public async Task<PaymentCollectionResult> Reconcile(Guid restaurantId, Guid id, bool cancelQr, CancellationToken ct)
    {
        collections.ResetTracking();
        var value = await collections.GetByIdAsync(id, ct)
            ?? throw new BillingException(404, "Không tìm thấy phiếu thanh toán.");
        if (value.RestaurantId != restaurantId)
        {
            throw new BillingException(403, "Phiếu không thuộc nhà hàng.");
        }

        var original = await shifts.GetDetailsAsync(value.CashShiftId, ct)
            ?? throw new BillingException(409, "Quầy của phiếu không còn khả dụng.");
        var active = await shifts.GetUnclosedAsync(original.CashRegisterId, ct);
        if (active.Count != 1)
        {
            throw new BillingException(409, "Quầy phải có một ca đang tiếp quản để đối soát.");
        }

        await Cashier(restaurantId, active[0].CashShiftId, ct, false);
        var attempt = value.Attempts.OrderByDescending(item => item.CreatedAt)
            .FirstOrDefault(item => item.MethodCode == PayOsStates.Method);
        if (attempt is null)
        {
            return PaymentCollectionService.Map(value);
        }

        return await Synchronize(restaurantId, id, attempt.PaymentCollectionAttemptId, cancelQr, ct);
    }

    public async Task<bool> ProcessWebhook(string payload, CancellationToken ct)
    {
        var webhook = provider.VerifyWebhook(payload);
        collections.ResetTracking();
        var value = await collections.GetByProviderCodeAsync(webhook.OrderCode, ct);
        if (value is null)
        {
            return false;
        }

        var attempt = value.Attempts.Single(item => item.ProviderOrderCode == webhook.OrderCode);
        await Synchronize(value.RestaurantId, value.PaymentCollectionId, attempt.PaymentCollectionAttemptId, false, ct);
        return true;
    }

    public async Task SynchronizePending(Guid id, CancellationToken ct)
    {
        collections.ResetTracking();
        var value = await collections.GetByIdAsync(id, ct);
        var attempt = value?.Attempts.OrderByDescending(item => item.CreatedAt)
            .FirstOrDefault(item => item.ProviderOrderCode.HasValue && item.Status is "Creating" or "Pending" or "Unknown");
        if (value is not null && attempt is not null)
        {
            await Synchronize(value.RestaurantId, id, attempt.PaymentCollectionAttemptId, false, ct);
        }
    }

    private async Task<PaymentCollectionResult> Synchronize(Guid restaurantId, Guid id, Guid attemptId,
        bool cancelQr, CancellationToken ct, PayOsProviderResult? createResult = null)
    {
        provider.EnsureConfigured();
        collections.ResetTracking();
        var initial = await collections.GetByIdAsync(id, ct)
            ?? throw new BillingException(404, "Không tìm thấy phiếu thanh toán.");
        if (initial.RestaurantId != restaurantId)
        {
            throw new BillingException(403, "Phiếu không thuộc nhà hàng.");
        }

        var initialAttempt = initial.Attempts.Single(item => item.PaymentCollectionAttemptId == attemptId);
        if (initialAttempt.Status == "Paid")
        {
            return PaymentCollectionService.Map(initial);
        }

        PayOsProviderResult? bank = null;
        try
        {
            bank = await provider.GetAsync(initialAttempt.ProviderOrderCode!.Value, ct);
            if ((cancelQr || initialAttempt.ExpiresAt <= clock.GetUtcNow().UtcDateTime)
                && bank.OrderCode == initialAttempt.ProviderOrderCode && bank.Amount == initialAttempt.Amount
                && bank.AmountPaid == 0 && bank.AmountRemaining == bank.Amount && bank.Transactions?.Count == 0
                && bank.Status is "PENDING" or "PROCESSING")
            {
                try
                {
                    await provider.CancelAsync(initialAttempt.ProviderOrderCode.Value, "Thu ngân yêu cầu đối soát/hủy QR phiếu thu", ct);
                }
                catch (PayOsClientException)
                {
                    // Re-query PayOS after an uncertain or rejected cancel (for example, customer paid right before cancel).
                }

                bank = await provider.GetAsync(initialAttempt.ProviderOrderCode.Value, ct);
            }
        }
        catch (PayOsClientException)
        {
            bank = null;
        }

        collections.ResetTracking();
        List<(Guid RestaurantId, Guid CustomerId, Guid BillId, decimal TotalAmount)> settledLoyalty = [];
        List<Bill> paidBills = [];
        var result = await work.ExecuteInTransactionAsync(async () =>
        {
            settledLoyalty = [];
            paidBills = [];
            var value = await Lock(restaurantId, id, ct);
            var attempt = value.Attempts.Single(item => item.PaymentCollectionAttemptId == attemptId);
            if (attempt.Status == "Paid" || attempt.Status == "ReviewRequired")
            {
                return PaymentCollectionService.Map(value);
            }

            if (bank is null)
            {
                // Unknown is deliberately blocking: an unavailable provider never proves that no money arrived.
                if (attempt.Status is not ("Cancelled" or "Expired" or "Failed"))
                {
                    attempt.Status = "Unknown";
                    attempt.ReconciliationReason = "Chưa xác minh được kết quả PayOS. Chưa được thu tiền mặt.";
                }

                return PaymentCollectionService.Map(value);
            }

            if (bank.OrderCode != attempt.ProviderOrderCode || bank.Amount != attempt.Amount
                || string.IsNullOrWhiteSpace(bank.LinkId) || bank.LinkId.Length > 100
                || (attempt.ProviderLinkId is not null && attempt.ProviderLinkId != bank.LinkId))
            {
                attempt.Status = "ReviewRequired";
                attempt.ReconciliationReason = "Giao dịch PayOS hoặc thông tin hóa đơn/ca chưa khớp. Cần đối soát trước khi thu tiếp.";
                return PaymentCollectionService.Map(value);
            }

            var createdMatches = createResult is not null
                && createResult.OrderCode == attempt.ProviderOrderCode
                && createResult.Amount == attempt.Amount && createResult.LinkId == bank.LinkId;
            attempt.ProviderLinkId = bank.LinkId;
            var checkoutUrl = !string.IsNullOrWhiteSpace(bank.CheckoutUrl)
                ? bank.CheckoutUrl
                : createdMatches ? createResult?.CheckoutUrl : null;
            if (checkoutUrl is not null && Uri.TryCreate(checkoutUrl, UriKind.Absolute, out var url)
                && url.Scheme == Uri.UriSchemeHttps && checkoutUrl.Length <= 2048)
            {
                attempt.CheckoutUrl = checkoutUrl;
            }

            attempt.QrCode = !string.IsNullOrWhiteSpace(bank.QrCode)
                ? bank.QrCode
                : createdMatches && !string.IsNullOrWhiteSpace(createResult?.QrCode)
                    ? createResult?.QrCode
                    : attempt.QrCode;
            if (bank.AmountPaid is null || bank.AmountRemaining is null || bank.Transactions is null)
            {
                attempt.Status = "Unknown";
                attempt.ReconciliationReason = "Chưa xác minh được kết quả PayOS. Chưa được thu tiền mặt.";
                return PaymentCollectionService.Map(value);
            }

            var zero = bank.AmountPaid == 0 && bank.AmountRemaining == bank.Amount && bank.Transactions.Count == 0;
            if (zero)
            {
                attempt.Status = bank.Status switch
                {
                    "CANCELLED" => "Cancelled",
                    "EXPIRED" => "Expired",
                    "FAILED" => "Failed",
                    "PENDING" or "PROCESSING" => "Pending",
                    _ => "Unknown"
                };
                attempt.ReconciliationReason = attempt.Status == "Pending" ? "Đang chờ khách chuyển khoản." : null;
                attempt.VerificationSource = attempt.Status is "Cancelled" or "Expired" or "Failed"
                    ? PayOsStates.ZeroVerified : null;
                return PaymentCollectionService.Map(value);
            }

            var reference = bank.Transactions.Count == 1 ? bank.Transactions[0].Reference : null;
            if (bank.Status != "PAID" || bank.AmountPaid != attempt.Amount || bank.AmountRemaining != 0
                || bank.Transactions.Count != 1 || bank.Transactions[0].Amount != attempt.Amount
                || string.IsNullOrWhiteSpace(reference) || reference.Length > 255
                || reference.Any(character => character < ' ' || character > '~'))
            {
                attempt.Status = "ReviewRequired";
                attempt.ReconciliationReason = "Giao dịch PayOS hoặc thông tin hóa đơn/ca chưa khớp. Cần đối soát trước khi thu tiếp.";
                return PaymentCollectionService.Map(value);
            }

            if (!await payments.LockBankReferenceAsync(reference, ct)
                || await collections.ReferenceUsedAsync(reference, attemptId, ct))
            {
                attempt.Status = "ReviewRequired";
                attempt.ReconciliationReason = "Giao dịch PayOS hoặc thông tin hóa đơn/ca chưa khớp. Cần đối soát trước khi thu tiếp.";
                return PaymentCollectionService.Map(value);
            }

            attempt.ProviderTransactionId = reference;
            if (value.Status != "Draft" || !attempt.CashShiftId.HasValue)
            {
                attempt.Status = "ReviewRequired";
                attempt.ReconciliationReason = "Giao dịch PayOS hoặc thông tin hóa đơn/ca chưa khớp. Cần đối soát trước khi thu tiếp.";
                return PaymentCollectionService.Map(value);
            }

            // Validate again while every original bill is locked. Do not run customer-driven updates from a webhook.
            Dictionary<Guid, Bill> locked;
            try
            {
                await LockSessions(value, ct);
                var shiftInfo = await shifts.GetDetailsAsync(attempt.CashShiftId.Value, ct)
                    ?? throw new BillingException(409, "Ca thu của QR không còn tồn tại.");
                await registers.LockByIdAsync(shiftInfo.CashRegisterId, ct);
                var receivingShift = await shifts.LockByIdAsync(attempt.CashShiftId.Value, ct);
                if (receivingShift?.Status != CashShiftStatuses.Active || receivingShift.ClosedAt.HasValue)
                {
                    throw new BillingException(409, "Ca thu đã đóng, cần đối soát khoản tiền đến muộn.");
                }

                locked = await LockBills(value, ct, verifySource: false);
                foreach (var bill in locked.Values.Where(bill => !IsSplit(bill)))
                {
                    await Checkout(bill, attempt.CashShiftId.Value, ct);
                }
            }
            catch (BillingException error) when (error.StatusCode is 404 or 409 or 503 or 504)
            {
                attempt.Status = "ReviewRequired";
                attempt.ReconciliationReason = "Giao dịch PayOS hoặc thông tin hóa đơn/ca chưa khớp. Cần đối soát trước khi thu tiếp.";
                return PaymentCollectionService.Map(value);
            }

            settledLoyalty = await Settle(value, attempt, locked, ct);
            paidBills = locked.Values.Where(b => !IsSplit(b) && b.Status == "Paid" && b.PaidAt.HasValue).ToList();
            return PaymentCollectionService.Map(value);
        }, ct);

        await AwardLoyaltyAsync(settledLoyalty, ct);
        await ClosePaidSessionsAsync(paidBills, ct);
        return result;
    }
}

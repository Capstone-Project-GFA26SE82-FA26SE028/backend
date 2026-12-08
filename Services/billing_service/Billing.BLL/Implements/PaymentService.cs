using System.Data.SqlTypes;
using System.Globalization;
using Billing.BLL.Interfaces;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Common.Pagination;
using Shared.Persistence.Interfaces;

namespace Billing.BLL.Implements;

public sealed class PaymentService(IPaymentRepository payments, IBillRepository bills,
    IBillCheckoutRepository checkouts, ICashShiftRepository shifts, ICashRegisterRepository registers,
    ICashMovementRepository movements, IUnitOfWork unitOfWork,
    IBillingAccess access, IBillService billService, ICheckoutSourceClient ordering,
    IOptions<CashRegisterAccessSettings> roles, IOptions<CashPaymentSettings> settings, TimeProvider clock,
    IVoucherRedemptionRepository? voucherRedemptions = null,
    ICustomerLoyaltyClient? loyaltyClient = null,
    IPayOsPaymentService? payOs = null, IPaymentMethodRepository? methods = null,
    IPaidSessionClosureClient? closure = null, IPaymentCollectionRepository? collections = null,
    IOnlinePaymentRepository? onlinePayments = null,
    IBillingSessionDisplayClient? sessionDisplays = null,
    IBillingStaffProfileClient? staffProfiles = null) : IPaymentService
{
    internal const decimal MaximumMoney = 9999999999999999.99m;

    public async Task<(PaymentDTO Payment, bool Created)> PayCash(Guid billId, string key,
        CreateCashPaymentDTO request, CancellationToken ct)
    {
        var result = await SettleCash(billId, key, request, null, ct);
        if (closure is not null)
        {
            var bill = await bills.GetDetailsAsync(billId, ct);
            var sessionId = bill?.BillLines.FirstOrDefault()?.TableSessionRef;
            if (sessionId.HasValue && bill?.PrimarySessionRef is null)
            {
                await closure.TryCloseAsync(result.Payment.RestaurantId, sessionId.Value, ct);
            }
        }

        return result;
    }

    public Task<(PaymentDTO Payment, bool Created)> ConfirmCashHandover(Guid paymentId, Guid billId, string key,
        CreateCashPaymentDTO request, CancellationToken ct)
    {
        return SettleCash(billId, key, request, paymentId, ct);
    }

    private async Task<(PaymentDTO Payment, bool Created)> SettleCash(Guid billId, string key,
        CreateCashPaymentDTO request, Guid? handoverPaymentId, CancellationToken ct)
    {
        try
        {
            return await SettleCashCore(billId, key, request, handoverPaymentId, ct);
        }
        catch (OpenPayOsException open)
        {
            if (payOs is not null)
            {
                try
                {
                    await payOs.Cancel(open.PaymentId, ct);
                }
                catch (BillingException error) when (error.StatusCode is 409 or 502 or 503 or 504)
                {
                    // A concurrent webhook or an uncertain cancel is resolved from the latest persisted state below.
                }

                payments.ResetProviderTracking();
                try
                {
                    return await SettleCashCore(billId, key, request, handoverPaymentId, ct);
                }
                catch (OpenPayOsException)
                {
                    // A verified terminal state is required before posting cash.
                }
            }

            throw new BillingException(409, "Chờ đối soát PayOS. Chưa ghi nhận tiền mặt.", "PendingReconciliation");
        }
    }

    private async Task<(PaymentDTO Payment, bool Created)> SettleCashCore(Guid billId, string key,
        CreateCashPaymentDTO request, Guid? handoverPaymentId, CancellationToken ct)
    {
        var actor = await access.GetCurrentScopeAsync(null, ct);
        RequireRole(actor, true);
        if (billId == Guid.Empty || request is null || request.CheckoutId == Guid.Empty
            || request.CashShiftId == Guid.Empty || !Guid.TryParse(key, out var requestId) || requestId == Guid.Empty
            || request.CashReceived is not decimal received || received < 0 || received > MaximumMoney
            || decimal.Truncate(received) != received)
        {
            throw new BillingException(400, "Vui lòng cung cấp mã hóa đơn, checkout, ca làm việc hợp lệ, Idempotency-Key UUID và số tiền mặt VND nguyên.");
        }

        key = requestId.ToString("N");
        var initial = await bills.GetDetailsAsync(billId, ct) ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
        RequireBranch(actor, initial.RestaurantId);
        var sessions = new[] { BillSessions.Primary(initial) };
        if (sessions.Length != 1 || sessions[0] == Guid.Empty)
        {
            throw new BillingException(409, "Hóa đơn phải xác định đúng một phiên bàn trước khi thanh toán.");
        }

        (PaymentDTO Payment, bool Created) settled;
        (Guid RestaurantId, Guid CustomerId, Guid BillId, decimal TotalAmount)? loyaltyPayload = null;
        try
        {
            settled = await unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                loyaltyPayload = null;
                if (!await payments.LockIdempotencyKeyAsync(key, ct) || !await bills.LockSessionAsync(sessions[0], ct))
                {
                    throw new BillingException(409, "Thanh toán đang bận. Vui lòng thử lại cùng Idempotency-Key.");
                }

                var verified = await access.GetCurrentScopeAsync(initial.RestaurantId, ct);
                RequireRole(verified, true);
                RequireBranch(verified, initial.RestaurantId);
                if (actor.UserId != verified.UserId)
                {
                    throw new BillingException(401, "Phiên đăng nhập nhân viên đã thay đổi. Vui lòng đăng nhập lại.");
                }

                var checkout = await checkouts.GetByIdAsync(request.CheckoutId, ct);
                var active = await checkouts.GetActiveAsync(sessions[0], ct);
                if (checkout is null || checkout.TableSessionRef != sessions[0] || checkout.BillId != billId
                    || checkout.ReleasedAt.HasValue || active?.CheckoutId != checkout.CheckoutId)
                {
                    throw new BillingException(409, "Hóa đơn này không có yêu cầu thanh toán đang hoạt động như yêu cầu.");
                }

                var existing = await payments.GetByKeyAsync(key, ct);
                if ((handoverPaymentId.HasValue && existing?.PaymentId != handoverPaymentId.Value)
                    || (!handoverPaymentId.HasValue && existing?.CashHandover is not null))
                {
                    throw new BillingException(409, "Dùng đúng yêu cầu xác nhận của khoản tiền mặt đã ghi nhận.");
                }

                if (existing is not null && (existing.BillId != billId || existing.CashShiftId != request.CashShiftId
                    || existing.CashReceived != received || existing.MethodCode != settings.Value.MethodCode))
                {
                    throw new BillingException(409, "Toàn bộ số tiền xác nhận phải khớp với khoản phục vụ đã ghi nhận.");
                }

                if (existing?.Status == PaymentStatuses.Paid)
                {
                    if (existing.ConfirmedByRef != verified.UserId)
                    {
                        throw new BillingException(403, "Chỉ thu ngân đã nhận tiền được gửi lại yêu cầu xác nhận.");
                    }

                    if (checkout.Status != PaymentStatuses.Paid || existing.Bill.Status != PaymentStatuses.Paid
                        || (handoverPaymentId.HasValue && !IsConfirmedHandover(existing)))
                    {
                        throw new BillingException(409, "Thanh toán đã lưu không phải là biên lai tiền mặt hoàn tất. Hãy kiểm tra trước khi thử lại.");
                    }

                    return (Map(existing, checkout.CheckoutId), false);
                }

                if (checkout.Status is not ("Presented" or PaymentStatuses.Paid) || !PayOsPaymentRules.HasPresentedBill(checkout))
                {
                    throw new BillingException(409, "Hãy giao hóa đơn để khách kiểm tra trước khi xác nhận tiền mặt.", "BillNotPresented");
                }

                var shiftInfo = await shifts.GetDetailsAsync(request.CashShiftId, ct)
                    ?? throw new BillingException(404, "Không tìm thấy ca làm việc tiền mặt.");
                RequireBranch(verified, shiftInfo.CashRegister.RestaurantId);
                if (shiftInfo.CashRegister.RestaurantId != initial.RestaurantId
                    || shiftInfo.CashRegisterId != checkout.CashRegisterId)
                {
                    throw new BillingException(409, "Ca làm việc tiền mặt và hóa đơn phải thuộc cùng một nhà hàng.");
                }

                var register = await registers.LockByIdAsync(shiftInfo.CashRegisterId, ct)
                    ?? throw new BillingException(404, "Không tìm thấy máy thu ngân.");
                var shift = await shifts.LockByIdAsync(request.CashShiftId, ct)
                    ?? throw new BillingException(404, "Không tìm thấy ca làm việc tiền mặt.");
                var unclosed = await shifts.GetUnclosedAsync(register.CashRegisterId, ct);
                if (shift.CashierUserRef != verified.UserId)
                {
                    throw new BillingException(403, "Thu ngân chỉ có thể thu tiền trong ca làm việc của chính mình.");
                }

                var bill = await bills.GetForRefreshAsync(billId, ct) ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
                if (collections is not null && (await collections.GetAllocationsAsync([billId], ct)).Count > 0)
                {
                    throw new BillingException(409, "Hóa đơn thuộc phiếu trả hộ/gộp. Thu qua phiếu hoặc hủy phiếu chưa thu trước.", "CollectionReserved");
                }

                var payOsAttempts = bill.Payments.Where(value => PayOsPaymentRules.BelongsToCheckout(value, checkout.CheckoutId)).ToArray();
                if (bill.RestaurantId == register.RestaurantId && payOsAttempts.Any(PayOsPaymentRules.IsVerifiedPaid))
                {
                    throw new BillingException(409, "Hóa đơn đã thanh toán qua PayOS. Trả lại toàn bộ tiền mặt đã nhận.",
                        "CashReturnRequired", received);
                }

                if (shift.ClosedAt.HasValue || shift.Status != CashShiftStatuses.Active
                    || unclosed.Count != 1 || unclosed[0].CashShiftId != shift.CashShiftId)
                {
                    throw new BillingException(409, "Ca làm việc đã chọn không phải là ca duy nhất đang hoạt động của máy thu ngân này.");
                }

                if (bill.RestaurantId != register.RestaurantId || bill.Status != "Unpaid" || bill.PaidAt.HasValue
                    || bill.Payments.Any(value => value.PaymentId != existing?.PaymentId && PayOsPaymentRules.IsBlocking(value)
                        && !PayOsPaymentRules.BelongsToCheckout(value, checkout.CheckoutId))
                    || bill.Currency != "VND" || bill.TotalAmount <= 0
                    || bill.TotalAmount > MaximumMoney || decimal.Truncate(bill.TotalAmount) != bill.TotalAmount)
                {
                    throw new BillingException(409, "Chỉ hóa đơn chưa thanh toán, số tiền nguyên dương VND và chưa có giao dịch mới có thể thanh toán tiền mặt.");
                }

                if (received < bill.TotalAmount)
                {
                    throw new BillingException(400, "Tiền khách đưa chưa đủ thanh toán hóa đơn.",
                        "InsufficientCash", bill.TotalAmount - received);
                }

                var payment = bill.Payments.SingleOrDefault(value => value.PaymentId == existing?.PaymentId);
                var handover = payment?.CashHandover;
                if (handoverPaymentId.HasValue && (payment is null || !PayOsPaymentRules.IsPendingCashHandover(payment)
                    || handover!.WaiterUserRef == Guid.Empty || payment.Amount != bill.TotalAmount || payment.CashReceived != received))
                {
                    throw new BillingException(409, "Bản ghi thu hộ không còn chờ bàn giao hoặc không khớp với hóa đơn.");
                }

                if (!handoverPaymentId.HasValue && (existing is not null || methods is null
                    || (await methods.LockByCodeAsync(settings.Value.MethodCode, ct))?.IsEnabled != true))
                {
                    throw new BillingException(409, "Không thể tạo khoản thu tiền mặt trực tiếp với yêu cầu này.");
                }

                var current = await billService.GetById(billId, ct);
                if (current.SourceStatus != "Current")
                {
                    throw new BillingException(current.SourceStatus == "Unavailable" ? 503 : 409,
                        "Nguồn hóa đơn không còn cập nhật. Chưa ghi nhận thanh toán; vui lòng kiểm tra lại đơn trước khi thu tiền mặt.");
                }

                var hash = BillCheckoutService.BillHash(current);
                if (hash != checkout.SourceHash)
                {
                    throw new BillingException(409, "Hóa đơn không khớp với danh sách món sẵn sàng thanh toán.");
                }

                await ordering.BindAsync(sessions[0], checkout.CheckoutId, billId, hash, ct);
                var expectedCash = shift.OpeningCash + await movements.GetTotalAsync(shift.CashShiftId, ct);
                if (expectedCash < 0 || expectedCash > MaximumMoney || expectedCash + bill.TotalAmount > MaximumMoney)
                {
                    throw new BillingException(409, "Số tiền mặt dự kiến sau giao dịch vượt quá giới hạn hỗ trợ. Chưa ghi nhận thanh toán.");
                }

                var outstanding = payOsAttempts.Where(PayOsPaymentRules.IsBlocking).ToArray();
                if (outstanding.Length > 1)
                {
                    throw new BillingException(409, "Chờ đối soát các giao dịch PayOS của hóa đơn.", "PendingReconciliation");
                }

                if (outstanding.Length == 1)
                {
                    if (outstanding[0].Status == PayOsStates.ReviewRequired)
                    {
                        throw new BillingException(409, "Chờ đối soát PayOS. Chưa ghi nhận tiền mặt.", "PendingReconciliation");
                    }

                    throw new OpenPayOsException(outstanding[0].PaymentId);
                }

                if (!bill.PrimarySessionRef.HasValue && (!handoverPaymentId.HasValue || payOsAttempts.Length > 0)
                    && !payOsAttempts.Any(value => value.Amount == bill.TotalAmount && PayOsPaymentRules.HasIssuedQr(value)
                        && PayOsPaymentRules.IsVerifiedZero(value)))
                {
                    throw new BillingException(409, "Cần tạo QR PayOS cho hóa đơn trước khi thu tiền mặt.", "QrRequired");
                }

                var paidAt = CashTimestamp(clock.GetUtcNow());
                if (handover is not null && handover.CollectedAt > paidAt)
                {
                    throw new BillingException(409, "Thời điểm xác nhận không hợp lệ so với thời điểm phục vụ thu hộ.");
                }

                if (payment is null)
                {
                    payment = new Payment
                    {
                        PaymentId = Guid.NewGuid(),
                        BillId = billId,
                        Bill = bill,
                        CashShiftId = shift.CashShiftId,
                        MethodCode = settings.Value.MethodCode,
                        Amount = bill.TotalAmount,
                        CashReceived = received,
                        ChangeAmount = received - bill.TotalAmount,
                        IdempotencyKey = key
                    };
                    await payments.AddAsync(payment);
                }

                payment.CashShift = shift;
                payment.Status = PaymentStatuses.Paid;
                payment.PaidAt = paidAt;
                payment.ConfirmedByRef = verified.UserId;
                payment.VerificationSource = PaymentStatuses.CashierVerification;
                if (handover is not null)
                {
                    handover.Status = CashHandoverStatuses.Confirmed;
                    handover.CashierUserRef = verified.UserId;
                    handover.ConfirmedAt = paidAt;
                    handover.ConfirmedAmount = received;
                }
                await movements.AddAsync(new CashMovement
                {
                    CashMovementId = Guid.NewGuid(),
                    CashShiftId = shift.CashShiftId,
                    PaymentId = payment.PaymentId,
                    Payment = payment,
                    Type = PaymentStatuses.SaleMovement,
                    SignedAmount = payment.Amount,
                    Reason = $"Thanh toán tiền mặt cho hóa đơn {bill.BillNumber}.",
                    PostedAt = paidAt,
                    IdempotencyKey = $"Sale:{payment.PaymentId:N}"
                });
                bill.Status = PaymentStatuses.Paid;
                bill.PaidAt = paidAt;
                checkout.Status = PaymentStatuses.Paid;
                await checkouts.MarkBillPaidAsync(bill.BillId, ct);
                if (voucherRedemptions is not null)
                {
                    var redemptions = await voucherRedemptions.GetByBillIdAsync(bill.BillId, ct);
                    foreach (var r in redemptions.Where(x => x.Status == "Reserved"))
                    {
                        r.Status = "Committed";
                        r.CommittedAt = paidAt;
                        await voucherRedemptions.UpdateAsync(r, ct);
                    }
                }
                if (bill.CustomerRef.HasValue && bill.CustomerRef.Value != Guid.Empty)
                {
                    loyaltyPayload = (bill.RestaurantId, bill.CustomerRef.Value, bill.BillId, bill.TotalAmount);
                }
                return (Map(payment, checkout.CheckoutId), true);
            }, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new BillingException(409, "Dữ liệu thanh toán đã thay đổi. Vui lòng tải lại và thử lại cùng Idempotency-Key.");
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException sql && sql.Number is 1205 or 2601 or 2627)
        {
            throw new BillingException(409, "Hệ thống thanh toán đang bận. Vui lòng thử lại cùng Idempotency-Key.");
        }
        catch (SqlException error) when (error.Number is 1205 or 1222)
        {
            throw new BillingException(409, "Thanh toán đang bận. Vui lòng thử lại cùng Idempotency-Key.");
        }

        if (settled.Created && loyaltyClient is not null && loyaltyPayload is { } earn)
        {
            await loyaltyClient.EarnPointsAsync(earn.RestaurantId, earn.CustomerId, earn.BillId, earn.TotalAmount, ct);
            await loyaltyClient.CommitPointsAsync(earn.RestaurantId, earn.BillId, ct);
        }

        return settled;
    }

    public async Task<PaymentDTO> GetById(Guid id, CancellationToken ct)
    {
        var actor = await access.GetCurrentScopeAsync(null, ct);
        RequireRole(actor, false);
        if (id == Guid.Empty)
        {
            throw new BillingException(400, "Mã thanh toán không hợp lệ hoặc bị trống.");
        }

        var payment = await payments.GetDetailsAsync(id, ct) ?? throw new BillingException(404, "Không tìm thấy thanh toán.");
        RequireBranch(actor, payment.Bill.RestaurantId);
        var bill = await bills.GetDetailsAsync(payment.BillId, ct)
            ?? throw new BillingException(409, "Không thể xác minh hóa đơn thanh toán.");
        var sessionIds = bill.BillLines.Select(line => line.TableSessionRef).Distinct().ToArray();
        if (sessionIds.Length != 1)
        {
            throw new BillingException(409, "Thanh toán này không xác định được phiên bàn hợp lệ.");
        }

        var checkout = await checkouts.GetActiveAsync(sessionIds[0], ct);
        if (checkout?.BillId != payment.BillId || checkout.Status != PaymentStatuses.Paid)
        {
            throw new BillingException(409, "Thanh toán này chưa có biên lai checkout hoàn tất.");
        }

        return Map(payment, checkout.CheckoutId);
    }

    public async Task<PaymentListPageDTO> GetAll(PaymentListQueryDTO query, CancellationToken ct)
    {
        var actor = await access.GetCurrentScopeAsync(query.RestaurantId, ct);
        RequireRole(actor, false);
        if (query is null
            || !new PaginationRequest { Page = query.Page, PageSize = query.PageSize }.IsValid()
            || query.RestaurantId == Guid.Empty
            || query.Search?.Length > 100
            || query.Search?.Any(char.IsControl) == true)
        {
            throw new BillingException(400, "Vui lòng cung cấp thông tin phân trang và tìm kiếm thanh toán hợp lệ.");
        }

        if (!actor.IsAdministrator && actor.RestaurantIds.Count == 0)
        {
            throw new BillingException(403, "Yêu cầu được phân công vào nhà hàng đang hoạt động.");
        }

        if (query.RestaurantId.HasValue)
        {
            RequireBranch(actor, query.RestaurantId.Value);
        }

        DateOnly? fromDate = null;
        if (!string.IsNullOrWhiteSpace(query.From))
        {
            if (!DateOnly.TryParseExact(query.From.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedFrom))
            {
                throw new BillingException(400, "Ngày bắt đầu phải theo định dạng yyyy-MM-dd.");
            }
            fromDate = parsedFrom;
        }

        DateOnly? toDate = null;
        if (!string.IsNullOrWhiteSpace(query.To))
        {
            if (!DateOnly.TryParseExact(query.To.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
            {
                throw new BillingException(400, "Ngày kết thúc phải theo định dạng yyyy-MM-dd.");
            }
            toDate = parsedTo;
        }

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
        {
            throw new BillingException(400, "Ngày kết thúc phải bằng hoặc sau ngày bắt đầu.");
        }

        var allowedRestaurants = actor.IsAdministrator ? null : actor.RestaurantIds;
        var dineInRows = await payments.GetRestaurantPaymentsAsync(allowedRestaurants, query.RestaurantId, ct);
        var onlineRows = onlinePayments is null
            ? []
            : await onlinePayments.GetByRestaurantAsync(allowedRestaurants, query.RestaurantId, ct);

        var sessionMap = await ResolveSessionDisplaysAsync(dineInRows, ct);
        var staffMap = await ResolveStaffNamesAsync(dineInRows, ct);
        var vietnamOffset = TimeSpan.FromHours(7);

        var combined = new List<PaymentListItemDTO>(dineInRows.Count + onlineRows.Count);
        foreach (var payment in dineInRows)
        {
            var cashierId = payment.ConfirmedByRef ?? payment.CashShift?.CashierUserRef;
            var cashierName = cashierId.HasValue && staffMap.TryGetValue(cashierId.Value, out var name) ? name : null;
            var sessionIds = payment.Bill.BillLines.Select(line => line.TableSessionRef).Where(id => id != Guid.Empty).Distinct().ToArray();
            var tableCodes = sessionIds
                .Where(sessionMap.ContainsKey)
                .SelectMany(id => sessionMap[id].Tables)
                .DistinctBy(t => t.TableId)
                .Select(t => t.TableCode.StartsWith("Bàn", StringComparison.OrdinalIgnoreCase) ? t.TableCode : $"Bàn {t.TableCode}")
                .ToArray();
            var tableLabel = tableCodes.Length > 0 ? string.Join(", ", tableCodes) : "Tại bàn";
            var createdAtUtc = payment.PaidAt
                ?? payment.ExpiredAt?.AddMinutes(-15)
                ?? payment.CashHandover?.CollectedAt
                ?? payment.Bill.CreatedAt;

            combined.Add(new PaymentListItemDTO
            {
                Id = payment.PaymentId,
                BillId = payment.BillId,
                BillNumber = payment.Bill.BillNumber,
                RestaurantId = payment.Bill.RestaurantId,
                Channel = "DineIn",
                TableLabel = tableLabel,
                MethodCode = payment.MethodCode,
                Status = NormalizePaymentStatus(payment.Status),
                RawStatus = payment.Status,
                Currency = string.IsNullOrWhiteSpace(payment.Bill.Currency) ? "VND" : payment.Bill.Currency,
                Amount = payment.Amount,
                CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc)),
                PaidAt = payment.PaidAt.HasValue
                    ? new DateTimeOffset(DateTime.SpecifyKind(payment.PaidAt.Value, DateTimeKind.Utc))
                    : null,
                CashierUserRef = cashierId,
                CashierName = cashierName,
                ShiftLabel = FormatShiftLabel(payment.CashShift, vietnamOffset),
                Reference = !string.IsNullOrWhiteSpace(payment.ProviderTransactionId)
                    ? payment.ProviderTransactionId
                    : !string.IsNullOrWhiteSpace(payment.ProviderOrderCode)
                        ? payment.ProviderOrderCode
                        : null,
                CashReceived = payment.CashReceived,
                ChangeAmount = payment.ChangeAmount,
                Note = BuildDineInNote(payment)
            });
        }

        foreach (var online in onlineRows)
        {
            var createdAtUtc = online.PaidAt ?? online.ExpiresAt.AddMinutes(-15);
            combined.Add(new PaymentListItemDTO
            {
                Id = online.OrderId,
                BillId = null,
                BillNumber = $"PAYOS-{online.ProviderOrderCode}",
                RestaurantId = online.RestaurantId,
                Channel = "Takeaway",
                TableLabel = "Mang đi",
                MethodCode = PayOsStates.Method,
                Status = NormalizePaymentStatus(online.Status),
                RawStatus = online.Status,
                Currency = "VND",
                Amount = online.Amount,
                CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc)),
                PaidAt = online.PaidAt.HasValue
                    ? new DateTimeOffset(DateTime.SpecifyKind(online.PaidAt.Value, DateTimeKind.Utc))
                    : null,
                CashierUserRef = null,
                CashierName = null,
                ShiftLabel = "Đơn mang đi PayOS",
                Reference = !string.IsNullOrWhiteSpace(online.TransactionReference)
                    ? online.TransactionReference
                    : online.ProviderOrderCode.ToString(CultureInfo.InvariantCulture),
                CashReceived = null,
                ChangeAmount = null,
                Note = BuildOnlineNote(online)
            });
        }

        var search = query.Search?.Trim();
        var methodFilter = query.MethodCode?.Trim();
        var statusFilter = query.Status?.Trim();

        var filtered = combined.Where(item =>
        {
            if (!string.IsNullOrWhiteSpace(methodFilter)
                && !string.Equals(item.MethodCode, methodFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(statusFilter)
                && !string.Equals(item.Status, statusFilter, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(item.RawStatus, statusFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (fromDate.HasValue || toDate.HasValue)
            {
                var localDate = DateOnly.FromDateTime(item.CreatedAt.ToOffset(vietnamOffset).DateTime);
                if (fromDate.HasValue && localDate < fromDate.Value)
                {
                    return false;
                }
                if (toDate.HasValue && localDate > toDate.Value)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var matched = item.Id.ToString().Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (item.BillNumber?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)
                    || item.TableLabel.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (item.CashierName?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)
                    || (item.CashierUserRef?.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) == true)
                    || (item.Reference?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
                if (!matched)
                {
                    return false;
                }
            }

            return true;
        })
        .OrderByDescending(item => item.CreatedAt)
        .ThenByDescending(item => item.Id)
        .ToList();

        var paidItems = filtered.Where(item => item.Status == PaymentStatuses.Paid).ToArray();
        var pendingItems = filtered.Where(item => item.Status == PayOsStates.Pending).ToArray();

        return new PaymentListPageDTO
        {
            Items = filtered.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToArray(),
            TotalCount = filtered.Count,
            Page = query.Page,
            PageSize = query.PageSize,
            Summary = new PaymentListSummaryDTO
            {
                TotalPaidAmount = paidItems.Sum(item => item.Amount),
                PaidCount = paidItems.Length,
                CashPaidAmount = paidItems.Where(item => string.Equals(item.MethodCode, settings.Value.MethodCode, StringComparison.OrdinalIgnoreCase)).Sum(item => item.Amount),
                BankTransferPaidAmount = paidItems.Where(item => string.Equals(item.MethodCode, PayOsStates.Method, StringComparison.OrdinalIgnoreCase)).Sum(item => item.Amount),
                PendingAmount = pendingItems.Sum(item => item.Amount),
                PendingCount = pendingItems.Length
            }
        };
    }

    private async Task<Dictionary<Guid, BillingSessionDisplayDTO>> ResolveSessionDisplaysAsync(
        IReadOnlyCollection<Payment> rows,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, BillingSessionDisplayDTO>();
        if (sessionDisplays is null || rows.Count == 0)
        {
            return result;
        }

        foreach (var group in rows.GroupBy(payment => payment.Bill.RestaurantId))
        {
            var sessionIds = group.SelectMany(payment => payment.Bill.BillLines.Select(line => line.TableSessionRef))
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            if (sessionIds.Length == 0)
            {
                continue;
            }

            try
            {
                var displays = await sessionDisplays.GetByIdsAsync(group.Key, sessionIds, ct);
                foreach (var pair in displays)
                {
                    result[pair.Key] = pair.Value;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Table label enrichment is best-effort for historical payments.
            }
        }

        return result;
    }

    private async Task<Dictionary<Guid, string>> ResolveStaffNamesAsync(
        IReadOnlyCollection<Payment> rows,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        if (staffProfiles is null || rows.Count == 0)
        {
            return result;
        }

        foreach (var group in rows.GroupBy(payment => payment.Bill.RestaurantId))
        {
            var userIds = group.Select(payment => payment.ConfirmedByRef ?? payment.CashShift?.CashierUserRef ?? Guid.Empty)
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            if (userIds.Length == 0)
            {
                continue;
            }

            try
            {
                var names = await staffProfiles.GetDisplayNamesAsync(group.Key, userIds, ct);
                foreach (var pair in names)
                {
                    result[pair.Key] = pair.Value;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Cashier name enrichment is best-effort.
            }
        }

        return result;
    }

    private static string NormalizePaymentStatus(string status)
    {
        return status switch
        {
            PaymentStatuses.Paid => PaymentStatuses.Paid,
            PayOsStates.Pending or PayOsStates.Creating or PayOsStates.Unknown or PayOsStates.CancelRequested
                or PayOsStates.ReviewRequired or CashHandoverStatuses.PendingPayment => PayOsStates.Pending,
            "Failed" or "Expired" => "Failed",
            "Cancelled" or "RefundPending" or "Refunded" => "Cancelled",
            _ => PayOsStates.Pending
        };
    }

    private static string? FormatShiftLabel(CashShift? shift, TimeSpan offset)
    {
        if (shift is null)
        {
            return null;
        }

        var opened = new DateTimeOffset(DateTime.SpecifyKind(shift.OpenedAt, DateTimeKind.Utc)).ToOffset(offset);
        if (shift.ClosedAt.HasValue)
        {
            var closed = new DateTimeOffset(DateTime.SpecifyKind(shift.ClosedAt.Value, DateTimeKind.Utc)).ToOffset(offset);
            return $"Ca {opened:HH:mm} – {closed:HH:mm} ({opened:dd/MM})";
        }

        return $"Ca mở lúc {opened:HH:mm} ({opened:dd/MM})";
    }

    private static string? BuildDineInNote(Payment payment)
    {
        if (payment.Status == PayOsStates.ReviewRequired)
        {
            return "Giao dịch PayOS cần đối soát.";
        }
        if (payment.Status == "Expired")
        {
            return "Mã thanh toán PayOS đã hết hạn.";
        }
        if (payment.Status == "Cancelled")
        {
            return "Yêu cầu thanh toán đã được hủy.";
        }
        if (payment.Status == "Failed")
        {
            return "Giao dịch chưa được xác nhận thành công.";
        }
        if (payment.Status == CashHandoverStatuses.PendingPayment || payment.CashHandover?.Status == CashHandoverStatuses.Pending)
        {
            return "Phục vụ đã thu hộ tiền mặt, đang chờ thu ngân xác nhận.";
        }
        if (payment.Status is PayOsStates.Pending or PayOsStates.Creating or PayOsStates.Unknown or PayOsStates.CancelRequested)
        {
            return "Đang chờ khách hoàn tất chuyển khoản.";
        }

        return null;
    }

    private static string? BuildOnlineNote(OnlinePayment online)
    {
        return online.Status switch
        {
            "RefundPending" => string.IsNullOrWhiteSpace(online.RefundReason) ? "Đang chờ xác minh hoàn tiền." : $"Chờ hoàn tiền: {online.RefundReason}",
            "Refunded" => string.IsNullOrWhiteSpace(online.RefundReason) ? "Đã hoàn tiền đơn mang đi." : $"Đã hoàn tiền: {online.RefundReason}",
            "Cancelled" => "Yêu cầu thanh toán đã được hủy.",
            "Failed" or "Expired" => "Giao dịch chưa được xác nhận thành công.",
            "Pending" => "Đang chờ khách hoàn tất chuyển khoản.",
            _ => null
        };
    }

    private void RequireRole(BillingAccessScope actor, bool write)
    {
        if (actor.UserId == Guid.Empty)
        {
            throw new BillingException(401, "Yêu cầu phiên đăng nhập nhân viên hợp lệ.");
        }

        var cashier = roles.Value.CashierRoleIds.Contains(actor.RoleId, StringComparer.Ordinal);
        var manager = roles.Value.ManagerRoleIds.Contains(actor.RoleId, StringComparer.Ordinal);
        if (write ? actor.IsAdministrator || !cashier : !actor.IsAdministrator && !cashier && !manager)
        {
            throw new BillingException(403, write ? "Chỉ thu ngân được phân công mới có thể thu tiền mặt." : "Yêu cầu quyền xem thông tin thanh toán.");
        }
    }

    private static void RequireBranch(BillingAccessScope actor, Guid restaurantId)
    {
        if (!actor.IsAdministrator && !actor.RestaurantIds.Contains(restaurantId))
        {
            throw new BillingException(403, "Yêu cầu phân công đang hoạt động tại nhà hàng này.");
        }
    }

    private static PaymentDTO Map(Payment payment, Guid checkoutId)
    {
        var sale = payment.CashMovements.ToArray();
        if (payment.Status != PaymentStatuses.Paid || payment.CashReceived is not decimal received
            || payment.ChangeAmount is not decimal change || payment.PaidAt is not DateTime paidAt
            || payment.ConfirmedByRef is not Guid cashier || sale.Length != 1
            || sale[0].Type != PaymentStatuses.SaleMovement || sale[0].SignedAmount != payment.Amount
            || sale[0].CashShiftId != payment.CashShiftId || received - change != payment.Amount)
        {
            throw new BillingException(409, "Biên lai tiền mặt đã lưu chưa đầy đủ hoặc không nhất quán. Vui lòng kiểm tra lại trước khi tiếp tục.");
        }

        return new PaymentDTO
        {
            PaymentId = payment.PaymentId,
            BillId = payment.BillId,
            BillNumber = payment.Bill.BillNumber,
            RestaurantId = payment.Bill.RestaurantId,
            CheckoutId = checkoutId,
            CashShiftId = payment.CashShiftId,
            CashRegisterId = payment.CashShift.CashRegisterId,
            MethodCode = payment.MethodCode,
            Status = payment.Status,
            Currency = payment.Bill.Currency,
            Amount = payment.Amount,
            CashReceived = received,
            ChangeAmount = change,
            ConfirmedByRef = cashier,
            PaidAt = new DateTimeOffset(DateTime.SpecifyKind(paidAt, DateTimeKind.Utc)),
            CashMovementId = sale[0].CashMovementId
        };
    }

    internal static bool IsConfirmedHandover(Payment payment)
    {
        return payment.CashHandover is { } handover && handover.Status == CashHandoverStatuses.Confirmed
            && handover.WaiterUserRef != Guid.Empty && handover.PaymentId == payment.PaymentId
            && handover.CashierUserRef.HasValue && handover.CashierUserRef == payment.ConfirmedByRef
            && handover.ConfirmedAt.HasValue && handover.ConfirmedAt == payment.PaidAt
            && handover.CollectedAt <= handover.ConfirmedAt && handover.ConfirmedAmount == payment.CashReceived;
    }

    private sealed class OpenPayOsException(Guid paymentId) : Exception
    {
        public Guid PaymentId { get; } = paymentId;
    }

    internal static DateTime CashTimestamp(DateTimeOffset now)
    {
        return DateTime.SpecifyKind(new SqlDateTime(now.UtcDateTime).Value, DateTimeKind.Utc);
    }
}

using System.Data.SqlTypes;
using Billing.BLL.Interfaces;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Extensions.Options;
using Shared.Persistence.Interfaces;

namespace Billing.BLL.Implements;

public sealed partial class PaymentCollectionPaymentService(
    IPaymentCollectionRepository collections, IBillRepository bills, IPaymentRepository payments,
    IBillCheckoutRepository checkouts, ICashShiftRepository shifts, ICashRegisterRepository registers,
    IPaymentMethodRepository methods, ICashMovementRepository movements, IUnitOfWork work,
    IBillingAccess access, IBillService billService, IPayOsClient provider,
    IOptions<CashPaymentSettings> cash, IOptions<PayOsSettings> payOs, TimeProvider clock,
    ICustomerLoyaltyClient? loyalty = null, IVoucherRedemptionRepository? voucherRedemptions = null,
    IPaidSessionClosureClient? closure = null, IBillSourceClient? splitSource = null) : IPaymentCollectionPaymentService
{
    public async Task<PaymentCollectionResult> PayCash(Guid restaurantId, Guid id, string key,
        CollectionPaymentRequest request, CancellationToken ct)
    {
        key = Key(key);
        if (request.CashReceived is not decimal received || received < 0 || received > PaymentService.MaximumMoney
            || decimal.Truncate(received) != received)
        {
            throw new BillingException(400, "Nhập toàn bộ tiền khách đưa bằng VND nguyên, không âm.");
        }

        collections.ResetTracking();
        List<(Guid RestaurantId, Guid CustomerId, Guid BillId, decimal TotalAmount)> settledLoyalty = [];
        List<Bill> paidBills = [];
        var result = await work.ExecuteInTransactionAsync(async () =>
        {
            settledLoyalty = [];
            paidBills = [];
            var value = await Lock(restaurantId, id, ct);
            var actor = await Cashier(restaurantId, request.CashShiftId, ct, false);
            var existing = await ExistingAttempt(value, key, request, cash.Value.MethodCode, actor, ct);
            if (existing is not null)
            {
                return PaymentCollectionService.Map(value);
            }

            RequireDraft(value);
            await LockSessions(value, ct);
            await Cashier(restaurantId, request.CashShiftId, ct, true);
            var locked = await LockBills(value, ct);
            await RequireMethod(cash.Value.MethodCode, ct);
            var amount = value.Bills.Sum(bill => bill.TotalAmount);
            if (received < amount)
            {
                throw new BillingException(400, "Tiền khách đưa chưa đủ.", "InsufficientCash", amount - received);
            }

            foreach (var bill in locked.Values)
            {
                if (IsSplit(bill))
                {
                    continue;
                }
                var checkout = await Checkout(bill, request.CashShiftId, ct);
                if (!PayOsPaymentRules.HasPresentedBill(checkout) || checkout.Status != "Presented")
                {
                    throw new BillingException(409, "Hãy đưa phiếu cho khách kiểm tra trước khi xác nhận tiền mặt.", "BillNotPresented");
                }
            }

            var attempt = Attempt(value, key, request.CashShiftId, actor, cash.Value.MethodCode);
            attempt.CashReceived = received;
            attempt.ChangeAmount = received - amount;
            settledLoyalty = await Settle(value, attempt, locked, ct);
            paidBills = locked.Values.Where(b => !IsSplit(b) && b.Status == "Paid" && b.PaidAt.HasValue).ToList();
            return PaymentCollectionService.Map(value);
        }, ct);

        await AwardLoyaltyAsync(settledLoyalty, ct);
        await ClosePaidSessionsAsync(paidBills, ct);
        return result;
    }

    private async Task<PaymentCollection> Lock(Guid restaurantId, Guid id, CancellationToken ct)
    {
        if (id == Guid.Empty || restaurantId == Guid.Empty)
        {
            throw new BillingException(400, "Mã nhà hàng hoặc phiếu thanh toán không hợp lệ.");
        }

        if (!await payments.LockIdempotencyKeyAsync("Collection:" + id.ToString("N"), ct))
        {
            throw new BillingException(409, "Phiếu thanh toán đang được xử lý. Vui lòng thử lại.");
        }

        var value = await collections.GetByIdAsync(id, ct)
            ?? throw new BillingException(404, "Không tìm thấy phiếu thanh toán.");
        if (value.RestaurantId != restaurantId)
        {
            throw new BillingException(403, "Phiếu không thuộc nhà hàng đang thao tác.");
        }

        return value;
    }

    private async Task<Guid> Cashier(Guid restaurantId, Guid shiftId, CancellationToken ct, bool lockShift)
    {
        var actor = await access.GetCurrentScopeAsync(restaurantId, ct);
        if (actor.UserId == Guid.Empty || actor.IsAdministrator || actor.RoleId != "cashier"
            || !actor.RestaurantIds.Contains(restaurantId))
        {
            throw new BillingException(403, "Yêu cầu thu ngân được phân công tại nhà hàng.");
        }

        var details = await shifts.GetDetailsAsync(shiftId, ct)
            ?? throw new BillingException(404, "Không tìm thấy ca thu ngân.");
        if (details.CashRegister.RestaurantId != restaurantId || details.CashierUserRef != actor.UserId
            || details.Status != CashShiftStatuses.Active || details.ClosedAt.HasValue)
        {
            throw new BillingException(409, "Ca phải đang mở, thuộc thu ngân và đúng nhà hàng.");
        }

        if (lockShift)
        {
            await registers.LockByIdAsync(details.CashRegisterId, ct);
            details = await shifts.LockByIdAsync(shiftId, ct)
                ?? throw new BillingException(409, "Ca không còn khả dụng.");
            var current = await shifts.GetUnclosedAsync(details.CashRegisterId, ct);
            if (details.Status != CashShiftStatuses.Active || details.ClosedAt.HasValue
                || current.Count != 1 || current[0].CashShiftId != shiftId)
            {
                throw new BillingException(409, "Ca đã thay đổi hoặc quầy chưa có một ca duy nhất tiếp quản.");
            }
        }

        return actor.UserId;
    }

    private async Task LockSessions(PaymentCollection value, CancellationToken ct)
    {
        var ids = new HashSet<Guid>();
        foreach (var allocation in value.Bills)
        {
            var bill = await bills.GetDetailsAsync(allocation.BillId, ct)
                ?? throw new BillingException(409, "Không tìm thấy hóa đơn trong phiếu.");
            if (bill.RestaurantId != value.RestaurantId)
            {
                throw new BillingException(403, "Hóa đơn không thuộc nhà hàng của phiếu.");
            }

            var sessions = bill.BillLines.Select(line => line.TableSessionRef).Distinct().ToArray();
            if (sessions.Length != 1 || sessions[0] == Guid.Empty)
            {
                throw new BillingException(409, "Hóa đơn không xác định đúng một phiên bàn.");
            }

            ids.Add(sessions[0]);
        }

        foreach (var sessionId in ids.Order())
        {
            if (!await bills.LockSessionAsync(sessionId, ct))
            {
                throw new BillingException(409, "Phiên bàn đang được xử lý.");
            }
        }
    }

    private async Task<Dictionary<Guid, Bill>> LockBills(PaymentCollection value, CancellationToken ct, bool verifySource = true)
    {
        var result = new Dictionary<Guid, Bill>();
        foreach (var allocation in value.Bills.OrderBy(bill => bill.BillId))
        {
            var initial = await bills.GetDetailsAsync(allocation.BillId, ct)
                ?? throw new BillingException(409, "Hóa đơn trong phiếu không còn tồn tại.");
            var sessions = initial.BillLines.Select(line => line.TableSessionRef).Distinct().ToArray();
            if (sessions.Length != 1 || sessions[0] == Guid.Empty || !await bills.LockSessionAsync(sessions[0], ct))
            {
                throw new BillingException(409, "Phiên bàn đang được xử lý hoặc không hợp lệ.");
            }

            var bill = await bills.GetForRefreshAsync(initial.BillId, ct)
                ?? throw new BillingException(409, "Hóa đơn không còn khả dụng.");
            if (bill.RestaurantId != value.RestaurantId || bill.Status != "Unpaid" || bill.PaidAt.HasValue
                || PaymentCollectionService.BillHash(bill) != allocation.BillHash
                || bill.Payments.Any(payment => PayOsPaymentRules.IsBlocking(payment)
                    && !CollectionPaymentVerification.IsVerified(payment, cash.Value.MethodCode)))
            {
                throw new BillingException(409, "Hóa đơn đã đổi, đã thanh toán hoặc có giao dịch cần đối soát.");
            }

            var lineIds = bill.BillLines.Select(line => line.BillLineId).ToHashSet();
            var selected = value.SponsoredItems.Where(item => lineIds.Contains(item.BillLineId)).ToArray();
            if (selected.Length == 0 || selected.Sum(item => item.SubTotal) != allocation.SubTotal
                || selected.Sum(item => item.DiscountAmount) != allocation.DiscountAmount
                || selected.Sum(item => item.VatAmount) != allocation.VatAmount
                || selected.Sum(item => item.ServiceAmount) != allocation.ServiceAmount
                || selected.Sum(item => item.TotalAmount) != allocation.TotalAmount)
            {
                throw new BillingException(409, "Thông tin món trong phiếu bị thiếu hoặc không khớp. Hủy phiếu chưa thu và lập lại.");
            }

            var prior = bill.Payments.Where(payment => payment.Status == "Paid").Sum(payment => payment.Amount);
            if (bill.TotalAmount - prior != allocation.RemainingBefore || allocation.TotalAmount <= 0
                || allocation.TotalAmount > allocation.RemainingBefore)
            {
                throw new BillingException(409, "Số dư hóa đơn đã thay đổi. Không được thu bằng phiếu cũ.");
            }

            if (IsSplit(bill))
            {
                var draft = await collections.GetSessionDraftAsync(bill.BillId, ct);
                if (draft is null || draft.RestaurantId != value.RestaurantId || draft.Id != value.PaymentCollectionId
                    || draft.TableSessionId != sessions[0] || draft.PaidAt.HasValue || draft.CancelledAt.HasValue)
                {
                    throw new BillingException(409, "Phiếu tách không còn hiệu lực.");
                }
                if (verifySource && splitSource is not null)
                {
                    var source = await splitSource.GetBySessionAsync(sessions[0], ct);
                    var items = source.Items.ToDictionary(item => item.OrderItemId);
                    if (source.RestaurantId != value.RestaurantId || bill.BillLines.Any(line =>
                        !items.TryGetValue(line.OrderItemRef, out var item)
                        || item.Quantity - item.PendingCancellationQuantity < line.Quantity
                        || BillService.UnitPrice(item.Item) != line.UnitPriceSnapshot))
                    {
                        throw new BillingException(409, "Món đã thay đổi. Hãy hủy phiếu tách và chọn lại.");
                    }
                }
            }
            else if (verifySource && (await billService.GetById(bill.BillId, ct)).SourceStatus != "Current")
            {
                throw new BillingException(409, "Nguồn món đã thay đổi hoặc chưa xác minh được. Chưa thể thu tiền.");
            }

            result.Add(bill.BillId, bill);
        }

        if (result.Count == 0)
        {
            throw new BillingException(409, "Phiếu chưa có hóa đơn để thanh toán.");
        }

        return result;
    }

    private static bool IsSplit(Bill bill) => bill.BillNumber.StartsWith("SPL-", StringComparison.Ordinal);

    private async Task<BillCheckout> Checkout(Bill bill, Guid shiftId, CancellationToken ct)
    {
        var sessionId = bill.BillLines.First().TableSessionRef;
        var checkout = await checkouts.GetActiveAsync(sessionId, ct);
        var shift = await shifts.GetDetailsAsync(shiftId, ct);
        if (checkout?.BillId != bill.BillId || !PayOsPaymentRules.CanUsePreparedBill(checkout)
            || checkout.CashRegisterId != shift?.CashRegisterId
            || checkout.SourceHash != PayOsPaymentService.Hash(bill))
        {
            throw new BillingException(409, "Hóa đơn phải được chốt tại đúng quầy trước khi thu.");
        }

        return await checkouts.GetByIdAsync(checkout.CheckoutId, ct)
            ?? throw new BillingException(409, "Lần chốt hóa đơn không còn khả dụng.");
    }

    private async Task<PaymentCollectionAttempt?> ExistingAttempt(PaymentCollection value, string key,
        CollectionPaymentRequest request, string method, Guid actor, CancellationToken ct)
    {
        if (!await payments.LockIdempotencyKeyAsync("CollectionAttempt:" + key, ct))
        {
            throw new BillingException(409, "Yêu cầu thu đang được xử lý. Gửi lại cùng Idempotency-Key.");
        }

        var previous = await collections.GetAttemptByKeyAsync(value.RestaurantId, key, ct);
        if (previous is not null && (previous.PaymentCollectionId != value.PaymentCollectionId
            || previous.MethodCode != method || previous.CashShiftId != request.CashShiftId
            || previous.CreatedByRef != actor || previous.CashReceived != request.CashReceived))
        {
            throw new BillingException(409, "Idempotency-Key đã dùng với phiếu, số tiền hoặc người thao tác khác.");
        }

        return previous;
    }

    private static void RequireDraft(PaymentCollection value)
    {
        if (value.Status != "Draft" || value.Attempts.Any(attempt =>
            attempt.Status is not ("Failed" or "Cancelled" or "Expired") || attempt.VerificationSource != PayOsStates.ZeroVerified))
        {
            throw new BillingException(409, "Phiếu đã thu hoặc có giao dịch đang xử lý. Chờ đối soát trước khi thao tác.",
                "PendingReconciliation");
        }
    }

    private async Task RequireMethod(string methodCode, CancellationToken ct)
    {
        if ((await methods.LockByCodeAsync(methodCode, ct))?.IsEnabled != true)
        {
            throw new BillingException(409, "Phương thức thanh toán chưa được bật.");
        }
    }

    private PaymentCollectionAttempt Attempt(PaymentCollection value, string key, Guid shiftId, Guid actor, string method)
    {
        var attempt = new PaymentCollectionAttempt
        {
            PaymentCollectionAttemptId = Guid.NewGuid(),
            RestaurantId = value.RestaurantId,
            PaymentCollectionId = value.PaymentCollectionId,
            CashShiftId = shiftId,
            CreatedByRef = actor,
            IdempotencyKey = key,
            MethodCode = method,
            Status = "Creating",
            Amount = value.Bills.Sum(bill => bill.TotalAmount),
            CreatedAt = clock.GetUtcNow().UtcDateTime
        };
        value.Attempts.Add(attempt);
        collections.AddAttempt(attempt);
        return attempt;
    }

    private async Task<List<(Guid RestaurantId, Guid CustomerId, Guid BillId, decimal TotalAmount)>> Settle(
        PaymentCollection value, PaymentCollectionAttempt attempt,
        IReadOnlyDictionary<Guid, Bill> locked, CancellationToken ct)
    {
        var loyaltyBills = new List<(Guid RestaurantId, Guid CustomerId, Guid BillId, decimal TotalAmount)>();
        var at = DateTime.SpecifyKind(new SqlDateTime(clock.GetUtcNow().UtcDateTime).Value, DateTimeKind.Utc);
        foreach (var allocation in value.Bills)
        {
            var bill = locked[allocation.BillId];
            var checkout = IsSplit(bill) ? null : await Checkout(bill, attempt.CashShiftId!.Value, ct);
            var payment = new Payment
            {
                PaymentId = Guid.NewGuid(),
                BillId = bill.BillId,
                CashShiftId = attempt.CashShiftId!.Value,
                MethodCode = attempt.MethodCode,
                Status = "Paid",
                Amount = allocation.TotalAmount,
                PaidAt = at,
                VerificationSource = CollectionPaymentVerification.Source,
                IdempotencyKey = "Collection:" + attempt.PaymentCollectionAttemptId.ToString("N") + ":" + bill.BillId.ToString("N"),
                ConfirmedByRef = attempt.MethodCode == cash.Value.MethodCode ? attempt.CreatedByRef : null,
                CashReceived = attempt.MethodCode == cash.Value.MethodCode ? allocation.TotalAmount : null,
                ChangeAmount = attempt.MethodCode == cash.Value.MethodCode ? 0 : null
            };
            await payments.AddAsync(payment);
            allocation.PaymentId = payment.PaymentId;
            allocation.Payment = payment;
            if (attempt.MethodCode == cash.Value.MethodCode)
            {
                await movements.AddAsync(new CashMovement
                {
                    CashMovementId = Guid.NewGuid(),
                    CashShiftId = payment.CashShiftId,
                    PaymentId = payment.PaymentId,
                    Type = PaymentStatuses.SaleMovement,
                    SignedAmount = payment.Amount,
                    PostedAt = at,
                    Reason = "Thu phiếu " + value.Code,
                    IdempotencyKey = payment.IdempotencyKey
                });
            }

            var paidBefore = bill.Payments.Where(item => item.PaymentId != payment.PaymentId && item.Status == "Paid")
                .Sum(item => item.Amount);
            if (paidBefore + payment.Amount == bill.TotalAmount)
            {
                bill.Status = "Paid";
                bill.PaidAt = at;
                if (checkout is null)
                {
                    var draft = await collections.GetSessionDraftAsync(bill.BillId, ct)
                        ?? throw new BillingException(409, "Thiếu phiếu tách.");
                    draft.PaidAt = at;
                }
                else
                {
                    checkout.Status = "Paid";
                }
                if (voucherRedemptions is not null)
                {
                    var redemptions = await voucherRedemptions.GetByBillIdAsync(bill.BillId, ct);
                    foreach (var redemption in redemptions.Where(item => item.Status == "Reserved"))
                    {
                        redemption.Status = "Committed";
                        redemption.CommittedAt = at;
                        await voucherRedemptions.UpdateAsync(redemption, ct);
                    }
                }

                if (bill.CustomerRef.HasValue && bill.CustomerRef.Value != Guid.Empty)
                {
                    loyaltyBills.Add((bill.RestaurantId, bill.CustomerRef.Value, bill.BillId, bill.TotalAmount));
                }
            }
        }

        attempt.Status = "Paid";
        attempt.ReconciliationReason = null;
        attempt.VerificationSource = attempt.MethodCode == cash.Value.MethodCode
            ? PaymentStatuses.CashierVerification : PayOsStates.QueryVerified;
        attempt.PaidAt = at;
        value.Status = "Paid";
        value.PaidAt = at;
        return loyaltyBills;
    }

    private async Task AwardLoyaltyAsync(
        IReadOnlyList<(Guid RestaurantId, Guid CustomerId, Guid BillId, decimal TotalAmount)> settledBills,
        CancellationToken ct)
    {
        if (loyalty is null || settledBills.Count == 0)
        {
            return;
        }

        foreach (var item in settledBills)
        {
            await loyalty.EarnPointsAsync(item.RestaurantId, item.CustomerId, item.BillId, item.TotalAmount, ct);
            await loyalty.CommitPointsAsync(item.RestaurantId, item.BillId, ct);
        }
    }

    private async Task ClosePaidSessionsAsync(IReadOnlyList<Bill> paidBills, CancellationToken ct)
    {
        if (closure is null || paidBills.Count == 0)
        {
            return;
        }

        foreach (var paidBill in paidBills)
        {
            await PaidBillSessions.TryClose(paidBill, checkouts, closure, ct);
        }
    }

    private static string Key(string text)
    {
        if (!Guid.TryParse(text, out var id) || id == Guid.Empty)
        {
            throw new BillingException(400, "Idempotency-Key phải là UUID hợp lệ.");
        }

        return id.ToString("N");
    }
}

using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

internal static class ShiftReconciliationCalculator
{
    public static ShiftReconciliationDTO Calculate(CashShift shift, IReadOnlyList<Payment> payments,
        IReadOnlyList<CashMovement> movements, IReadOnlyDictionary<Guid, int> billPaymentCounts, string cashMethod, bool singleActiveShift)
    {
        var unverifiedHandoverPaymentIds = payments
            .Where(payment => payment.Status == CashHandoverStatuses.PendingPayment
                || (payment.CashHandover is not null && !PaymentService.IsConfirmedHandover(payment)))
            .Select(payment => payment.PaymentId).ToHashSet();
        var cashMovements = movements.Where(movement => movement.Type != PaymentStatuses.SaleMovement
            || movement.PaymentId is not Guid paymentId || !unverifiedHandoverPaymentIds.Contains(paymentId)).ToArray();

        var result = new ShiftReconciliationDTO
        {
            CashShiftId = shift.CashShiftId,
            RestaurantId = shift.CashRegister.RestaurantId,
            Status = shift.Status,
            OpeningCash = shift.OpeningCash,
            MovementTotal = cashMovements.Sum(value => value.SignedAmount),
            SaleTotal = cashMovements.Where(value => value.Type == PaymentStatuses.SaleMovement).Sum(value => value.SignedAmount),
            CashInTotal = movements.Where(value => value.Type == CashMovementTypes.CashIn).Sum(value => value.SignedAmount),
            CashOutTotal = -movements.Where(value => value.Type == CashMovementTypes.CashOut).Sum(value => value.SignedAmount),
            BankTransferTotal = payments.Where(payment => PayOsPaymentRules.IsVerifiedPaid(payment)
                || (payment.MethodCode == PayOsStates.Method && CollectionPaymentVerification.IsVerified(payment, cashMethod)))
                .Sum(value => value.Amount),
            PaymentCount = payments.Count
        };
        result.ExpectedCash = checked(result.OpeningCash + result.MovementTotal);
        if (shift.Status != CashShiftStatuses.Active || shift.ClosedAt.HasValue)
        {
            Add(result, "ShiftNotActive", "Ca thu ngân không hoạt động.");
        }
        else if (!singleActiveShift)
        {
            Add(result, "InconsistentActiveShift", "Quầy thu ngân không có duy nhất ca đang hoạt động này.");
        }

        if (shift.OpeningCash < 0 || result.ExpectedCash < 0 || result.ExpectedCash > 9999999999999999.99m
            || decimal.Round(result.ExpectedCash, 2) != result.ExpectedCash)
        {
            Add(result, "InvalidExpectedCash", "Số tiền mặt dự kiến âm hoặc nằm ngoài phạm vi số tiền của báo cáo.");
        }

        foreach (var payment in payments)
        {
            if (PayOsPaymentRules.IsVerifiedZero(payment) || PayOsPaymentRules.IsSupersededCash(payment))
            {
                continue;
            }

            if (payment.CollectionAllocation is not null)
            {
                if (!CollectionPaymentVerification.IsVerified(payment, cashMethod)
                    || payment.Bill.RestaurantId != shift.CashRegister.RestaurantId)
                {
                    Add(result, "UnverifiedCollectionAllocation", "Khoản thu trả hộ/gộp thiếu chứng cứ phân bổ hợp lệ.", payment.PaymentId);
                }

                continue;
            }

            if (!billPaymentCounts.TryGetValue(payment.BillId, out var paymentCount) || paymentCount != 1)
            {
                Add(result, "DuplicateBillPayments", "Hóa đơn này có nhiều bản ghi thanh toán, nằm ngoài quy trình thanh toán một lần được hỗ trợ.", payment.PaymentId);
            }

            if (PayOsPaymentRules.IsPayOs(payment))
            {
                if (!PayOsPaymentRules.IsVerifiedPaid(payment) || payment.Bill.RestaurantId != shift.CashRegister.RestaurantId)
                {
                    Add(result, "UnresolvedPayOsPayment", "Khoản thanh toán PayOS chưa được xác minh là đã thanh toán đủ hoặc đã kết thúc mà không phát sinh tiền.", payment.PaymentId);
                }

                continue;
            }

            if (payment.Status == CashHandoverStatuses.PendingPayment)
            {
                Add(result, "UnresolvedPayment", "Thu ngân chưa xác nhận bàn giao khoản tiền phục vụ thu hộ.", payment.PaymentId);
                continue;
            }

            if (payment.Status != PaymentStatuses.Paid)
            {
                Add(result, "UnresolvedPayment", "Khoản thanh toán chưa ở trạng thái đã thanh toán; vui lòng xử lý kết quả trước khi đóng ca.", payment.PaymentId);
            }

            if (payment.MethodCode != cashMethod || payment.VerificationSource != PaymentStatuses.CashierVerification
                || payment.ProviderOrderCode is not null || payment.ProviderTransactionId is not null || payment.Refunds.Count != 0)
            {
                Add(result, "UnsupportedPaymentFlow", "Khoản thanh toán này nằm ngoài quy trình thu ngân thanh toán bằng tiền mặt được hỗ trợ.", payment.PaymentId);
            }

            if (payment.CashHandover is not null && !PaymentService.IsConfirmedHandover(payment))
            {
                Add(result, "UnsupportedCashHandover", "Bàn giao tiền mặt chưa xác nhận hoặc không khớp với khoản thanh toán.", payment.PaymentId);
            }

            if (payment.Amount <= 0 || decimal.Truncate(payment.Amount) != payment.Amount
                || payment.CashReceived is not decimal received || payment.ChangeAmount is not decimal change
                || received < payment.Amount || change < 0 || decimal.Truncate(received) != received
                || decimal.Truncate(change) != change || received - change != payment.Amount
                || payment.PaidAt is null || payment.ConfirmedByRef != shift.CashierUserRef || shift.CashierUserRef == Guid.Empty
                || payment.Bill.Status != PaymentStatuses.Paid || payment.Bill.PaidAt != payment.PaidAt
                || payment.Bill.TotalAmount != payment.Amount || payment.Bill.Currency != "VND"
                || payment.Bill.RestaurantId != shift.CashRegister.RestaurantId)
            {
                Add(result, "InconsistentCashPayment", "Khoản thanh toán, tiền khách đưa hoặc tiền thừa, thu ngân hoặc hóa đơn đã thanh toán không khớp khi đối soát.", payment.PaymentId);
            }

            var linked = payment.CashMovements.ToArray();
            if (linked.Length != 1 || linked[0].CashShiftId != shift.CashShiftId
                || linked[0].Type != PaymentStatuses.SaleMovement || linked[0].SignedAmount != payment.Amount
                || linked[0].PostedAt != payment.PaidAt)
            {
                Add(result, "InconsistentSale", "Khoản thanh toán phải có đúng một bút toán bán hàng tương ứng trong ca này.", payment.PaymentId);
            }
        }

        foreach (var group in movements.GroupBy(value => value.IdempotencyKey, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
        {
            foreach (var movement in group)
            {
                Add(result, "DuplicateMovementKey", "Nhiều bút toán dùng chung một khóa yêu cầu; vui lòng kiểm tra trước khi đóng ca.", movement.PaymentId, movement.CashMovementId);
            }
        }

        var paymentIds = payments.Select(value => value.PaymentId).ToHashSet();
        foreach (var movement in movements)
        {
            if (movement.Type == PaymentStatuses.SaleMovement)
            {
                if (!movement.PaymentId.HasValue || !paymentIds.Contains(movement.PaymentId.Value) || movement.SignedAmount <= 0)
                {
                    Add(result, "UnmatchedSale", "Bút toán bán hàng không liên kết với khoản thanh toán thuộc ca này.", movement.PaymentId, movement.CashMovementId);
                }
                else if (unverifiedHandoverPaymentIds.Contains(movement.PaymentId.Value))
                {
                    Add(result, "InconsistentSale", "Bút toán bán hàng gắn với khoản thu hộ chưa được xác nhận hợp lệ.",
                        movement.PaymentId, movement.CashMovementId);
                }
            }
            else if (movement.Type is CashMovementTypes.CashIn or CashMovementTypes.CashOut)
            {
                if (movement.PaymentId.HasValue || string.IsNullOrWhiteSpace(movement.Reason)
                    || (movement.Type == CashMovementTypes.CashIn ? movement.SignedAmount <= 0 : movement.SignedAmount >= 0))
                {
                    Add(result, "InconsistentManualMovement", "Giao dịch ngoài hóa đơn có dấu số tiền, lý do hoặc liên kết thanh toán không hợp lệ.", movement.PaymentId, movement.CashMovementId);
                }
            }
            else
            {
                Add(result, "UnsupportedMovement", "Vui lòng kiểm tra bút toán không được hỗ trợ trước khi đóng ca.", movement.PaymentId, movement.CashMovementId);
            }
        }

        result.CanClose = result.Blockers.Count == 0;
        return result;
    }

    private static void Add(ShiftReconciliationDTO result, string code, string message, Guid? paymentId = null, Guid? movementId = null)
    {
        result.Blockers.Add(new ReconciliationBlockerDTO
        {
            Code = code,
            Message = message,
            PaymentId = paymentId,
            CashMovementId = movementId
        });
    }
}

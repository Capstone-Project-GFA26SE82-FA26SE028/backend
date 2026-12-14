using Billing.Common.Constants;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

internal static class CollectionPaymentVerification
{
    public const string Source = "CollectionVerified";

    public static bool IsVerified(Payment payment, string cashMethod, bool ignoreRefundMovements = false)
    {
        var movements = payment.CashMovements.Where(value => !ignoreRefundMovements || value.Type != "Refund").ToArray();
        var allocation = payment.CollectionAllocation;
        var collection = allocation?.Collection;
        var paid = collection?.Attempts.Where(value => value.Status == "Paid").ToArray();
        if (allocation is null || collection is null || collection.Status != "Paid" || paid?.Length != 1
            || allocation.PaymentId != payment.PaymentId || allocation.BillId != payment.BillId
            || allocation.RestaurantId != payment.Bill.RestaurantId || collection.RestaurantId != allocation.RestaurantId
            || payment.Status != "Paid" || payment.VerificationSource != Source
            || payment.PaidAt is null || collection.PaidAt != payment.PaidAt
            || payment.Amount != allocation.TotalAmount || payment.Amount <= 0 || decimal.Truncate(payment.Amount) != payment.Amount)
        {
            return false;
        }

        var attempt = paid[0];
        if (attempt.PaidAt != payment.PaidAt || attempt.CashShiftId != payment.CashShiftId
            || attempt.MethodCode != payment.MethodCode || attempt.RestaurantId != collection.RestaurantId
            || attempt.Amount != collection.Bills.Sum(bill => bill.TotalAmount))
        {
            return false;
        }

        if (payment.MethodCode == cashMethod)
        {
            return attempt.VerificationSource == PaymentStatuses.CashierVerification && attempt.CreatedByRef.HasValue && attempt.CreatedByRef != Guid.Empty
                && attempt.CashReceived >= attempt.Amount && attempt.ChangeAmount == attempt.CashReceived - attempt.Amount
                && payment.ConfirmedByRef == attempt.CreatedByRef && payment.CashReceived == payment.Amount
                && payment.ChangeAmount == 0 && movements.Length == 1
                && movements.Single().Type == PaymentStatuses.SaleMovement
                && movements.Single().SignedAmount == payment.Amount
                && movements.Single().CashShiftId == payment.CashShiftId;
        }

        return attempt.VerificationSource == PayOsStates.QueryVerified && payment.MethodCode == PayOsStates.Method && attempt.ProviderOrderCode > 0
            && !string.IsNullOrWhiteSpace(attempt.ProviderLinkId) && !string.IsNullOrWhiteSpace(attempt.ProviderTransactionId)
            && attempt.CashReceived is null && attempt.ChangeAmount is null
            && payment.ConfirmedByRef is null && payment.CashReceived is null && payment.ChangeAmount is null
            && movements.Length == 0;
    }
}

using Billing.DAL.Models;

namespace Billing.BLL.Implements;

internal static class ReportRefundValidation
{
    public static CashMovement? VerifiedCash(Refund refund, Guid restaurantId, string cashMethod)
    {
        var payment = refund.Payment;
        if (refund.Status != "Completed" || refund.CompletedAt is null || payment?.PaidAt is null
            || payment.Bill.RestaurantId != restaurantId || payment.MethodCode != cashMethod
            || refund.CompletedAt < payment.PaidAt || refund.Amount <= 0
            || decimal.Truncate(refund.Amount) != refund.Amount || refund.Amount > payment.Amount
            || string.IsNullOrWhiteSpace(refund.IdempotencyKey))
        {
            return null;
        }

        if (!ReportPaymentValidation.DineIn(payment, cashMethod))
        {
            return null;
        }

        var allRefunds = payment.CashMovements.Where(value => value.Type == "Refund").ToArray();
        if (allRefunds.Any(value => value.SignedAmount >= 0)
            || allRefunds.Sum(value => value.SignedAmount) < -payment.Amount)
        {
            return null;
        }

        var movements = payment.CashMovements.Where(value => value.Type == "Refund"
            && value.PaymentId == payment.PaymentId && value.PostedAt == refund.CompletedAt
            && value.SignedAmount == -refund.Amount && value.IdempotencyKey == refund.IdempotencyKey).ToArray();
        if (movements.Length != 1 || movements[0].CashShift?.CashRegister?.RestaurantId != restaurantId
            || movements[0].CashShift.CashierUserRef == Guid.Empty)
        {
            return null;
        }

        return movements[0];
    }

    public static decimal? DishRevenue(Refund refund)
    {
        try
        {
            var bill = refund.Payment.Bill;
            if (!BillReportValidation.RevenueMatches(bill) || refund.RefundLines.Count == 0
                || refund.RefundLines.Sum(line => line.Amount) != refund.Amount
                || refund.RefundLines.Select(line => line.BillLineId).Distinct().Count() != refund.RefundLines.Count)
            {
                return null;
            }

            decimal revenue = 0;
            decimal total = 0;
            foreach (var line in refund.RefundLines)
            {
                var original = bill.BillLines.SingleOrDefault(value => value.BillLineId == line.BillLineId);
                if (original is null || line.Quantity <= 0 || line.Quantity > original.Quantity || line.Amount <= 0)
                {
                    return null;
                }

                var ratio = line.Quantity / original.Quantity;
                var net = decimal.Round((original.Quantity * original.UnitPriceSnapshot - original.DiscountAllocated) * ratio, 2, MidpointRounding.AwayFromZero);
                var vat = decimal.Round(original.VatAllocated * ratio, 2, MidpointRounding.AwayFromZero);
                var fee = decimal.Round(original.ServiceAllocated * ratio, 2, MidpointRounding.AwayFromZero);
                if (decimal.Round(net + vat + fee, 0, MidpointRounding.AwayFromZero) != line.Amount)
                {
                    return null;
                }

                revenue += net;
                total += net + vat + fee;
            }

            return decimal.Round(total, 0, MidpointRounding.AwayFromZero) == refund.Amount ? revenue : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}

using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

public static class CollectionAllocation
{
    public static CollectionAmount Portion(Bill bill, BillLine line, decimal previousQuantity, decimal quantity)
    {
        if (bill.TotalAmount <= 0 || bill.BillLines.Any(value => value.Quantity < 0 || value.UnitPriceSnapshot < 0
            || value.DiscountAllocated < 0 || value.ServiceAllocated < 0 || value.VatAllocated < 0))
        {
            throw new BillingException(409, "Snapshot hóa đơn không hợp lệ để phân bổ thanh toán.");
        }

        if (line.Quantity <= 0 || quantity <= 0 || decimal.Truncate(quantity) != quantity
            || previousQuantity < 0 || previousQuantity > line.Quantity || quantity > line.Quantity - previousQuantity)
        {
            throw new BillingException(409, "Số lượng trả hộ vượt số lượng còn lại của dòng món.");
        }

        var lines = bill.BillLines.Where(value => value.Quantity > 0).OrderBy(value => value.BillLineId).ToArray();
        var gross = lines.Sum(value => value.Quantity * value.UnitPriceSnapshot);
        var discount = lines.Sum(value => value.DiscountAllocated);
        var vat = lines.Sum(value => value.VatAllocated);
        var service = lines.Sum(value => value.ServiceAllocated);
        if (gross != bill.SubTotal || discount != bill.DiscountAmount || vat != bill.VatAmount
            || service != bill.ServiceAmount || discount > gross
            || bill.TotalAmount != Money(gross - discount + vat + service))
        {
            throw new BillingException(409, "Snapshot tiền món, giảm giá, VAT hoặc phí không khớp hóa đơn.");
        }

        var weights = lines.Select(value => value.Quantity * value.UnitPriceSnapshot - value.DiscountAllocated
            + value.VatAllocated + value.ServiceAllocated).ToArray();
        if (weights.Any(value => value < 0) || weights.Sum() <= 0)
        {
            throw new BillingException(409, "Không thể phân bổ hóa đơn có tiền dòng không hợp lệ.");
        }

        decimal beforeWeight = 0;
        decimal totalForLine = 0;
        var totalWeight = weights.Sum();
        for (var index = 0; index < lines.Length; index++)
        {
            var endWeight = beforeWeight + weights[index];
            if (lines[index].BillLineId == line.BillLineId)
            {
                totalForLine = Money(bill.TotalAmount * (endWeight / totalWeight))
                    - Money(bill.TotalAmount * (beforeWeight / totalWeight));
                break;
            }

            beforeWeight = endWeight;
        }

        decimal Part(decimal amount, int decimals)
        {
            return decimal.Round(amount * ((previousQuantity + quantity) / line.Quantity), decimals, MidpointRounding.AwayFromZero)
                - decimal.Round(amount * (previousQuantity / line.Quantity), decimals, MidpointRounding.AwayFromZero);
        }

        return new CollectionAmount(Part(line.Quantity * line.UnitPriceSnapshot, 2), Part(line.DiscountAllocated, 2),
            Part(line.VatAllocated, 2), Part(line.ServiceAllocated, 2), Part(totalForLine, 0));
    }

    public static CollectionAmount Sum(IEnumerable<CollectionAmount> values)
    {
        var items = values.ToArray();
        return new CollectionAmount(items.Sum(value => value.SubTotal), items.Sum(value => value.DiscountAmount),
            items.Sum(value => value.VatAmount), items.Sum(value => value.ServiceAmount), items.Sum(value => value.TotalAmount));
    }

    private static decimal Money(decimal amount)
    {
        return decimal.Round(amount, 0, MidpointRounding.AwayFromZero);
    }
}

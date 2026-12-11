using Billing.Common.DTOs;
using Billing.Common.Exceptions;

namespace Billing.BLL.Implements;

internal static class BillItemReturns
{
    internal static void Validate(IReadOnlyList<BillItemReturnRequest>? requests)
    {
        if (requests is null || requests.Count > 500
            || requests.Any(value => value is null || value.OrderItemId == Guid.Empty || value.Quantity < 0
                || value.Kind is not ("Unused" or "NotServed")
                || value.Reason?.Length > 1000 || value.Reason?.Any(char.IsControl) == true)
            || requests.Select(value => value.OrderItemId).Distinct().Count() != requests.Count)
        {
            throw new BillingException(400, "Mỗi dòng trả cần mã món khác nhau, số lượng không âm và lý do tối đa 1000 ký tự.", "InvalidItemReturn");
        }
    }

    internal static void Apply(JointBillPlan plan)
    {
        Validate(plan.Request.Returns);
        var items = plan.Sources.SelectMany(value => value.Items).ToDictionary(value => value.OrderItemId);
        foreach (var item in items.Values)
        {
            item.Item.OrderedQuantity = item.Quantity;
            item.Item.ReturnedQuantity = 0;
            item.Item.ReturnReason = null;
            item.Item.ReturnKind = null;
        }

        foreach (var request in plan.Request.Returns)
        {
            if (!items.TryGetValue(request.OrderItemId, out var item))
            {
                throw new BillingException(409, "Món trả không thuộc phần tạm tính đã xác nhận. Vui lòng tải lại.", "ReturnItemUnavailable");
            }

            if (request.Quantity > item.Quantity)
            {
                throw new BillingException(409, "Số lượng trả vượt số lượng còn tính tiền của món. Vui lòng tải lại.", "ReturnQuantityExceeded");
            }

            item.Item.OrderedQuantity = item.Quantity;
            item.Item.ReturnedQuantity = request.Quantity;
            item.Item.ReturnReason = request.Quantity > 0 ? request.Reason?.Trim() : null;
            item.Item.ReturnKind = request.Quantity > 0 ? request.Kind : null;
        }
    }

    internal static int BillableQuantity(BillSourceLineDTO line)
    {
        return line.Quantity - line.Item.ReturnedQuantity;
    }

    internal static decimal? Cost(BillSourceLineDTO line, JointBillPlan plan)
    {
        if (line.CogsSnapshot is null or < 0)
        {
            return null;
        }

        var restored = plan.RestoredCosts.GetValueOrDefault(line.OrderItemId);
        if (restored < 0)
        {
            throw new BillingException(503, "Giá vốn nhập lại chưa khớp nguồn xuất kho. Chưa hoàn tất lập hóa đơn.", "ItemReturnPending");
        }

        // Cooking totals are rounded per task while lot costs retain eight decimals.
        // A return cannot leave negative expense because of those historical rounding boundaries.
        return decimal.Round(Math.Max(0, line.CogsSnapshot.Value - restored), 2, MidpointRounding.AwayFromZero);
    }
}

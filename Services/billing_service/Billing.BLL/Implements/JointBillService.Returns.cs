using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;
using Shared.Common.Billing;

namespace Billing.BLL.Implements;

public sealed partial class JointBillService
{
    private async Task VerifyReturnProofAfterFreeze(JointBill group, CancellationToken ct)
    {
        var plan = Plan(group);
        if (!plan.Request.Returns.Any(value => value.Quantity > 0 && value.Kind == "Unused"))
        {
            return;
        }

        var fresh = await Build(group.RestaurantId, plan.Request, group.JointBillId, ct);
        if (fresh.Preview.PreviewToken != plan.Preview.PreviewToken)
        {
            throw new BillingException(409, "Tạm tính hoặc nguồn xuất kho vừa thay đổi. Vui lòng xem lại trước khi lập.", "PreviewChanged");
        }
    }

    private static BillStockReturnCommand ReturnCommand(JointBill group, JointBillPlan plan)
    {
        return new BillStockReturnCommand
        {
            BillId = group.JointBillId,
            RestaurantId = group.RestaurantId,
            Items = plan.Sources.SelectMany(value => value.Items).Where(value => value.Item.ReturnedQuantity > 0)
                .Select(value => new BillStockReturnLine
                {
                    OrderItemId = value.OrderItemId,
                    OrderedQuantity = value.Quantity,
                    ReturnedQuantity = value.Item.ReturnedQuantity,
                    RestoreStock = value.Item.ReturnKind == "Unused" && value.CogsSnapshot.HasValue
                        && value.ActiveCookingTaskIds.Count > 0,
                    ActiveCookingTaskIds = value.ActiveCookingTaskIds.Order().ToList()
                }).ToList()
        };
    }

    private async Task<BillStockReturnResult> CommitReturns(JointBill group, CancellationToken ct)
    {
        var request = ReturnCommand(group, Plan(group));
        if (request.Items.Count == 0)
        {
            return new BillStockReturnResult();
        }

        if (returnInventory is null)
        {
            throw new BillingException(503, "Dịch vụ ghi nhận trả món chưa được cấu hình.", "ItemReturnPending");
        }

        return await returnInventory.CommitAsync(request, ct);
    }

    private async Task ReverseReturns(JointBill group, CancellationToken ct)
    {
        var request = ReturnCommand(group, Plan(group));
        if (request.Items.Count == 0)
        {
            return;
        }

        if (returnInventory is null)
        {
            throw new BillingException(503, "Chưa thể hoàn tác trả món. Các phiên chưa được giải phóng.", "ReturnReversalPending");
        }

        await returnInventory.ReverseAsync(request, ct);
    }
}

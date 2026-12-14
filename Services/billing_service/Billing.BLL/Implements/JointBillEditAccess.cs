using Billing.BLL.Interfaces;
using Billing.Common.Constants;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Extensions.Options;

namespace Billing.BLL.Implements;

public sealed class JointBillEditAccess(IJointBillRepository groups, IBillingAccess access,
    ICashShiftRepository shifts, IOptions<CashRegisterAccessSettings> roles) : IJointBillEditAccess
{
    public async Task RequireAsync(Bill bill, CancellationToken ct)
    {
        if (!bill.PrimarySessionRef.HasValue)
        {
            return;
        }

        var group = await groups.GetByBillAsync(bill.BillId, ct);
        var actor = await access.GetCurrentScopeAsync(bill.RestaurantId, ct);
        var shift = group is null ? null : await shifts.GetDetailsAsync(group.CashShiftId, ct);
        if (group?.Status != "Active" || actor.IsAdministrator || !actor.RestaurantIds.Contains(bill.RestaurantId)
            || !roles.Value.CashierRoleIds.Contains(actor.RoleId, StringComparer.Ordinal)
            || shift is null || shift.CashierUserRef != actor.UserId || shift.Status != CashShiftStatuses.Active
            || shift.ClosedAt.HasValue || shift.CashRegister.RestaurantId != bill.RestaurantId)
        {
            throw new BillingException(403, "Chỉ thu ngân đang mở ca của hóa đơn chung được cập nhật.", "CashShiftRequired");
        }
    }
}

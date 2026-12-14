using Billing.Common.Exceptions;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

public static class BillSessions
{
    public static Guid Primary(Bill value)
    {
        var ids = value.BillLines.Select(line => line.TableSessionRef).Distinct().ToArray();
        if (ids.Length == 0 || ids.Any(id => id == Guid.Empty)
            || (!value.PrimarySessionRef.HasValue && ids.Length != 1)
            || (value.PrimarySessionRef.HasValue && !ids.Contains(value.PrimarySessionRef.Value)))
        {
            throw new BillingException(409, "Không xác định được phiên thanh toán chính của hóa đơn.");
        }

        return value.PrimarySessionRef ?? ids[0];
    }

    public static void RequireUnprinted(Bill bill)
    {
        if (bill.PrimarySessionRef.HasValue && bill.PrebillPrintedAt.HasValue)
        {
            throw new BillingException(409, "Thu hồi phiếu tính tiền trước khi thay đổi số tiền.", "RecallRequired");
        }
    }
}

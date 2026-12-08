using Billing.BLL.Interfaces;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

internal static class PaidBillSessions
{
    public static async Task TryClose(Bill bill, IBillCheckoutRepository checkouts,
        IPaidSessionClosureClient closure, CancellationToken ct)
    {
        if (bill.Status != "Paid" || !bill.PaidAt.HasValue)
        {
            return;
        }

        var sessions = await checkouts.GetPaidSessionIdsAsync(bill.BillId, ct);
        using var fastPath = CancellationTokenSource.CreateLinkedTokenSource(ct);
        fastPath.CancelAfter(TimeSpan.FromSeconds(2));
        foreach (var sessionId in sessions)
        {
            if (fastPath.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await closure.TryCloseAsync(bill.RestaurantId, sessionId, fastPath.Token);
            }
            catch (OperationCanceledException) when (fastPath.IsCancellationRequested)
            {
                // Payment is committed. Restaurant's durable open-session scan retries the remainder.
                break;
            }
        }
    }
}

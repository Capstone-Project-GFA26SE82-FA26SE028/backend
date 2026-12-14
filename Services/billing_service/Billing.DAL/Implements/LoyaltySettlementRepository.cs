using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace Billing.DAL.Implements;

public sealed class LoyaltySettlementRepository(BillingDbContext db) : ILoyaltySettlementRepository
{
    public Task<List<LoyaltySettlementOutbox>> GetPendingAsync(DateTime now, CancellationToken ct)
    {
        return db.LoyaltySettlements.IgnoreQueryFilters().AsNoTracking()
            .Where(value => value.CompletedAt == null && value.NextAttemptAt <= now)
            .OrderBy(value => value.NextAttemptAt).ThenBy(value => value.BillId).Take(20).ToListAsync(ct);
    }

    public async Task<bool> TryClaimAsync(Guid billId, Guid token, DateTime now, CancellationToken ct)
    {
        var changed = await db.LoyaltySettlements.IgnoreQueryFilters()
            .Where(value => value.BillId == billId && value.CompletedAt == null && value.NextAttemptAt <= now)
            .ExecuteUpdateAsync(update => update.SetProperty(value => value.ClaimToken, token)
                .SetProperty(value => value.Attempts, value => value.Attempts + 1)
                .SetProperty(value => value.NextAttemptAt, now.AddMinutes(2)), ct);
        return changed == 1;
    }

    public async Task FinishAsync(Guid billId, Guid token, DateTime now, DateTime retryAt, string? errorCode, CancellationToken ct)
    {
        await db.LoyaltySettlements.IgnoreQueryFilters()
            .Where(value => value.BillId == billId && value.ClaimToken == token && value.CompletedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(value => value.CompletedAt, errorCode == null ? (DateTime?)now : null)
                .SetProperty(value => value.NextAttemptAt, retryAt)
                .SetProperty(value => value.LastErrorCode, errorCode)
                .SetProperty(value => value.ClaimToken, (Guid?)null), ct);
    }
}

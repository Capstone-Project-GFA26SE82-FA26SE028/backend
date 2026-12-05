using Billing.DAL.Models;

namespace Billing.DAL.Interfaces;

public interface ILoyaltySettlementRepository
{
    Task<List<LoyaltySettlementOutbox>> GetPendingAsync(DateTime now, CancellationToken ct);
    Task<bool> TryClaimAsync(Guid billId, Guid token, DateTime now, CancellationToken ct);
    Task FinishAsync(Guid billId, Guid token, DateTime now, DateTime retryAt, string? errorCode, CancellationToken ct);
}

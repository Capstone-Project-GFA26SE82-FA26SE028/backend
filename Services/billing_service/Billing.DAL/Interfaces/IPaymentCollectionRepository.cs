using Billing.DAL.Models;

namespace Billing.DAL.Interfaces;

public interface IPaymentCollectionRepository
{
    Task<PaymentCollection?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<List<PaymentCollection>> GetByBillIdAsync(Guid restaurantId, Guid billId, CancellationToken ct);
    Task<PaymentCollection?> GetByKeyAsync(Guid restaurantId, string key, CancellationToken ct);
    Task<List<PaymentCollectionBill>> GetAllocationsAsync(Guid[] billIds, CancellationToken ct);
    Task<List<SponsoredItem>> GetSponsoredItemsAsync(Guid[] lineIds, CancellationToken ct);
    Task AddAsync(PaymentCollection collection, CancellationToken ct);
    Task<SessionItemCollectionDraft?> GetSessionDraftAsync(Guid id, CancellationToken ct);
    Task<SessionItemCollectionDraft?> GetActiveSessionDraftAsync(Guid restaurantId, Guid tableSessionId, CancellationToken ct);
    Task<bool> HasActiveSessionDraftAsync(Guid tableSessionId, CancellationToken ct);
    Task<List<SessionItemCollectionDraft>> ListSessionSplitsAsync(Guid sessionId, CancellationToken ct);
    void AddSessionDraft(SessionItemCollectionDraft draft);
    void ResetTracking();
    void AddAttempt(PaymentCollectionAttempt attempt);
    Task<List<Guid>> GetUnresolvedAttemptIdsAsync(Guid shiftId, CancellationToken ct);
    Task<PaymentCollection?> GetByProviderCodeAsync(long code, CancellationToken ct);
    Task<PaymentCollectionAttempt?> GetAttemptByKeyAsync(Guid restaurantId, string key, CancellationToken ct);
    Task<bool> ReferenceUsedAsync(string reference, Guid exceptAttemptId, CancellationToken ct);
}

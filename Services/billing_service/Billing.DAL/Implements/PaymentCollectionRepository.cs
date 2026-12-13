using Billing.Common.Constants;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace Billing.DAL.Implements;

public sealed class PaymentCollectionRepository(BillingDbContext db) : IPaymentCollectionRepository
{
    public Task<PaymentCollection?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        return Query().SingleOrDefaultAsync(value => value.PaymentCollectionId == id, ct);
    }

    public Task<List<PaymentCollection>> GetByBillIdAsync(Guid restaurantId, Guid billId, CancellationToken ct)
    {
        return Query()
            .Where(value => value.RestaurantId == restaurantId
                && value.Status != "Cancelled"
                && value.Bills.Any(bill => bill.BillId == billId))
            .OrderBy(value => value.CreatedAt)
            .ToListAsync(ct);
    }

    public Task<PaymentCollection?> GetByKeyAsync(Guid restaurantId, string key, CancellationToken ct)
    {
        return Query().SingleOrDefaultAsync(value => value.RestaurantId == restaurantId && value.IdempotencyKey == key, ct);
    }

    public Task<List<PaymentCollectionBill>> GetAllocationsAsync(Guid[] billIds, CancellationToken ct)
    {
        return db.Set<PaymentCollectionBill>().Include(value => value.Collection)
            .Where(value => billIds.Contains(value.BillId) && value.Collection.Status != "Cancelled")
            .ToListAsync(ct);
    }

    public Task<List<SponsoredItem>> GetSponsoredItemsAsync(Guid[] lineIds, CancellationToken ct)
    {
        return db.Set<SponsoredItem>().Include(value => value.Collection)
            .Where(value => lineIds.Contains(value.BillLineId) && value.Collection.Status != "Cancelled")
            .ToListAsync(ct);
    }

    public Task AddAsync(PaymentCollection collection, CancellationToken ct)
    {
        return db.Set<PaymentCollection>().AddAsync(collection, ct).AsTask();
    }

    public Task<List<Guid>> GetUnresolvedAttemptIdsAsync(Guid shiftId, CancellationToken ct)
    {
        return db.Set<PaymentCollectionAttempt>().AsNoTracking()
            .Where(value => value.CashShiftId == shiftId
                && value.Status != "Paid"
                && !((value.Status == "Cancelled" || value.Status == "Expired" || value.Status == "Failed")
                    && value.VerificationSource == PayOsStates.ZeroVerified))
            .Select(value => value.PaymentCollectionAttemptId)
            .ToListAsync(ct);
    }

    public void AddAttempt(PaymentCollectionAttempt attempt)
    {
        db.Set<PaymentCollectionAttempt>().Add(attempt);
    }

    public Task<SessionItemCollectionDraft?> GetSessionDraftAsync(Guid id, CancellationToken ct)
    {
        return db.Set<SessionItemCollectionDraft>().SingleOrDefaultAsync(value => value.Id == id, ct);
    }

    public Task<SessionItemCollectionDraft?> GetActiveSessionDraftAsync(Guid restaurantId, Guid tableSessionId, CancellationToken ct)
    {
        return db.Set<SessionItemCollectionDraft>().SingleOrDefaultAsync(value =>
            value.RestaurantId == restaurantId && value.TableSessionId == tableSessionId
            && value.CancelledAt == null && value.PaidAt == null, ct);
    }

    public Task<bool> HasActiveSessionDraftAsync(Guid tableSessionId, CancellationToken ct)
    {
        return db.Set<SessionItemCollectionDraft>().IgnoreQueryFilters().AnyAsync(value =>
            value.TableSessionId == tableSessionId && value.CancelledAt == null && value.PaidAt == null, ct);
    }

    public Task<List<SessionItemCollectionDraft>> ListSessionSplitsAsync(Guid sessionId, CancellationToken ct)
    {
        return db.Set<SessionItemCollectionDraft>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.TableSessionId == sessionId && row.CancelledAt == null).ToListAsync(ct);
    }

    public void AddSessionDraft(SessionItemCollectionDraft draft)
    {
        db.Set<SessionItemCollectionDraft>().Add(draft);
    }

    public void ResetTracking()
    {
        db.ChangeTracker.Clear();
    }

    public Task<PaymentCollection?> GetByProviderCodeAsync(long code, CancellationToken ct)
    {
        return Query().SingleOrDefaultAsync(value => value.Attempts.Any(attempt => attempt.ProviderOrderCode == code), ct);
    }

    public Task<PaymentCollectionAttempt?> GetAttemptByKeyAsync(Guid restaurantId, string key, CancellationToken ct)
    {
        return db.Set<PaymentCollectionAttempt>().SingleOrDefaultAsync(value =>
            value.RestaurantId == restaurantId && value.IdempotencyKey == key, ct);
    }

    public async Task<bool> ReferenceUsedAsync(string reference, Guid exceptAttemptId, CancellationToken ct)
    {
        return await db.Set<PaymentCollectionAttempt>().IgnoreQueryFilters().AnyAsync(value =>
            value.ProviderTransactionId == reference && value.PaymentCollectionAttemptId != exceptAttemptId, ct)
            || await db.Payments.IgnoreQueryFilters().AnyAsync(value => value.ProviderTransactionId == reference, ct)
            || await db.OnlinePayments.IgnoreQueryFilters().AnyAsync(value => value.TransactionReference == reference, ct);
    }

    private IQueryable<PaymentCollection> Query()
    {
        return db.Set<PaymentCollection>().Include(value => value.Bills)
            .Include(value => value.SponsoredItems).Include(value => value.Attempts);
    }
}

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

    private IQueryable<PaymentCollection> Query()
    {
        return db.Set<PaymentCollection>().Include(value => value.Bills)
            .Include(value => value.SponsoredItems).Include(value => value.Attempts);
    }
}

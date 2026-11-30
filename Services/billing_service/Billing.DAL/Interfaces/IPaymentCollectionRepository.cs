using Billing.DAL.Models;

namespace Billing.DAL.Interfaces;

public interface IPaymentCollectionRepository
{
    Task<PaymentCollection?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<PaymentCollection?> GetByKeyAsync(Guid restaurantId, string key, CancellationToken ct);
    Task<List<PaymentCollectionBill>> GetAllocationsAsync(Guid[] billIds, CancellationToken ct);
    Task<List<SponsoredItem>> GetSponsoredItemsAsync(Guid[] lineIds, CancellationToken ct);
    Task AddAsync(PaymentCollection collection, CancellationToken ct);
}

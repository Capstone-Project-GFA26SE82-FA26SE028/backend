namespace Billing.BLL.Interfaces;

public interface ICustomerLoyaltyClient
{
    Task<Guid> ResolveForBillAsync(Guid restaurantId, Guid? customerId, string? phoneNumber, CancellationToken ct);
    Task EarnPointsAsync(Guid restaurantId, Guid customerId, Guid billId, decimal finalAmount, CancellationToken ct);
    Task CommitPointsAsync(Guid restaurantId, Guid billId, CancellationToken ct);
}

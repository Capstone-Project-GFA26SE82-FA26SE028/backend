using Billing.Common.DTOs;

namespace Billing.BLL.Interfaces;

public interface ICustomerLoyaltyClient
{
    Task<Guid> ResolveForBillAsync(Guid restaurantId, Guid? customerId, string? phoneNumber, CancellationToken ct);
    Task<BillingLoyaltyCustomerDTO?> GetCustomerAsync(Guid restaurantId, Guid customerId, CancellationToken ct);
    Task<BillingPointReservationDTO> ReservePointsAsync(Guid restaurantId, Guid customerId, Guid billId, int points, CancellationToken ct);
    Task CancelPointsAsync(Guid restaurantId, Guid billId, CancellationToken ct);
    Task EarnPointsAsync(Guid restaurantId, Guid customerId, Guid billId, decimal finalAmount, CancellationToken ct);
    async Task CompleteSettlementAsync(Guid restaurantId, Guid customerId, Guid billId, decimal finalAmount, CancellationToken ct)
    {
        await EarnPointsAsync(restaurantId, customerId, billId, finalAmount, ct);
        await CommitPointsAsync(restaurantId, billId, ct);
    }

    Task CommitPointsAsync(Guid restaurantId, Guid billId, CancellationToken ct);
}

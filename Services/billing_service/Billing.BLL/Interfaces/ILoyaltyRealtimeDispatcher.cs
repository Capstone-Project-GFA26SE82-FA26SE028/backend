namespace Billing.BLL.Interfaces;

public interface ILoyaltyRealtimeDispatcher
{
    Task DispatchPointsSettledAsync(Guid restaurantId, Guid customerId, Guid billId, CancellationToken ct);
}

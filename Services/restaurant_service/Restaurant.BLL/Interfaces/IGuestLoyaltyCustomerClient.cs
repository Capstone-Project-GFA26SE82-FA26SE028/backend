using Restaurant.Common.DTOs;

namespace Restaurant.BLL.Interfaces;

public interface IGuestLoyaltyCustomerClient
{
    Task<GuestLoyaltyCustomerDto> GetOrCreate(Guid sessionId, Guid restaurantId, string phone, CancellationToken ct);
}

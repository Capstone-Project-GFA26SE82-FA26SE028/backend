namespace Restaurant.Common.DTOs;

public sealed record GuestLoyaltyCustomerDto(Guid CustomerId, string CustomerName, int AvailablePoints, string LoyaltyTierName);

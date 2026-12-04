namespace Restaurant.Common.DTOs;

public sealed record ReservationExpirationEvent(
    Guid ReservationId,
    Guid RestaurantId,
    string RestaurantName,
    Guid? CustomerUserRef,
    string Action,
    string Status,
    Guid? TableSessionId);

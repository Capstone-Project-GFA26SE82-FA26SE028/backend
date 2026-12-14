namespace ApiGateway.Realtime;

public sealed class CustomerReservationRealtimeEvent
{
    public Guid CustomerUserId { get; init; }
    public Guid RestaurantId { get; init; }
    public Guid ReservationId { get; init; }
    public string RestaurantName { get; init; } = "";
    public string Action { get; init; } = "";
    public string Status { get; init; } = "";
    public string? AssignedAreaName { get; init; }
    public IReadOnlyList<string> AssignedTableCodes { get; init; } = [];
}

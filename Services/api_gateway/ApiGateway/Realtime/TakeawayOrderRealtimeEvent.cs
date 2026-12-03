namespace ApiGateway.Realtime;

public sealed class TakeawayOrderRealtimeEvent
{
    public Guid CustomerUserId { get; init; }
    public Guid RestaurantId { get; init; }
    public Guid OrderId { get; init; }
    public string Action { get; init; } = "";
    public string? Status { get; init; }
    public string? PaymentStatus { get; init; }
}

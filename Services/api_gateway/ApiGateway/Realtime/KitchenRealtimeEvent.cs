namespace ApiGateway.Realtime;

public sealed class KitchenRealtimeEvent
{
    public Guid RestaurantId { get; set; }

    public Guid? OrderId { get; set; }

    public Guid? KitchenTaskId { get; set; }

    public Guid[]? KitchenStationIds { get; set; }

    public string Action { get; set; } = string.Empty;
}

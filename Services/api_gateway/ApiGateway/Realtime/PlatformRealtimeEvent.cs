namespace ApiGateway.Realtime;

public sealed class PlatformRealtimeEvent
{
    public string Scope { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public Guid? UserId { get; set; }

    public Guid? RestaurantId { get; set; }

    public Guid? TransferId { get; set; }
}

namespace ApiGateway.Realtime;

public sealed class MenuRealtimeEvent
{
    public Guid RestaurantId { get; set; }

    public string Action { get; set; } = string.Empty;

    public Guid? ItemId { get; set; }

    public Guid? CategoryId { get; set; }

    public Guid? OptionId { get; set; }

    public Guid? OptionGroupId { get; set; }

    public string? Availability { get; set; }
}

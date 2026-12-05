using ApiGateway.DTOs.Ordering;

namespace ApiGateway.Realtime;

public sealed class CartRealtimeEvent
{
    public Guid TableSessionId { get; set; }

    public Guid? CartId { get; set; }

    public string? Version { get; set; }

    public string Action { get; set; } = string.Empty;

    public CartDTO? Cart { get; set; }
}

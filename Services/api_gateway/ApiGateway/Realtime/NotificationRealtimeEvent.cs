namespace ApiGateway.Realtime;

public sealed class NotificationRealtimeEvent
{
    public Guid NotificationId { get; set; }

    public Guid RestaurantId { get; set; }

    public string Type { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string EntityType { get; set; } = string.Empty;

    public Guid EntityId { get; set; }

    public DateTime CreatedAt { get; set; }
}

public sealed class NotificationDispatchRequest
{
    public Guid NotificationId { get; set; }

    public Guid RestaurantId { get; set; }

    public string Type { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string EntityType { get; set; } = string.Empty;

    public Guid EntityId { get; set; }

    public DateTime CreatedAt { get; set; }

    public List<Guid> RecipientUserIds { get; set; } = [];
}

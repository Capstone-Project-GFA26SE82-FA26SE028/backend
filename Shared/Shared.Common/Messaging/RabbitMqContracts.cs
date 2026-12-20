namespace Shared.Common.Messaging;

public sealed class TakeawayRealtimeMessage
{
    public Guid OrderId { get; set; }

    public Guid RestaurantId { get; set; }

    public Guid? CustomerUserId { get; set; }

    public string Action { get; set; } = string.Empty;

    public string? OrderStatus { get; set; }

    public string? PaymentStatus { get; set; }

    public string? DeliveryStatus { get; set; }
}

public sealed class ReservationRealtimeMessage
{
    public Guid ReservationId { get; set; }

    public Guid RestaurantId { get; set; }

    public string? RestaurantName { get; set; }

    public Guid? CustomerUserRef { get; set; }

    public string Action { get; set; } = string.Empty;

    public string? Status { get; set; }

    public Guid? TableSessionId { get; set; }
}

public sealed class LoyaltyRealtimeMessage
{
    public Guid RestaurantId { get; set; }

    public Guid CustomerId { get; set; }

    public Guid BillId { get; set; }

    public string Action { get; set; } = string.Empty;
}

public sealed class IdentityRealtimeMessage
{
    public string Scope { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public Guid? UserId { get; set; }

    public Guid? RestaurantId { get; set; }

    public Guid? SourceRestaurantId { get; set; }

    public Guid? TargetRestaurantId { get; set; }
}

public sealed class NotificationDispatchMessage
{
    public Guid NotificationId { get; set; }

    public Guid? RestaurantId { get; set; }

    public string Type { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string? EntityType { get; set; }

    public Guid? EntityId { get; set; }

    public DateTime CreatedAt { get; set; }

    public IReadOnlyList<Guid> RecipientUserIds { get; set; } = [];
}

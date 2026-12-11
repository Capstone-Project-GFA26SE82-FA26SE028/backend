namespace ApiGateway.Realtime;

public sealed class RestaurantStaffRealtimeEvent
{
    public Guid? EventId { get; set; }

    public Guid? JointBillId { get; set; }

    public IReadOnlyList<Guid> TableSessionIds { get; set; } = [];

    public IReadOnlyList<Guid> TableIds { get; set; } = [];
    public string? Status { get; set; }

    public DateTimeOffset? OccurredAt { get; set; }

    public Guid RestaurantId { get; set; }

    public string Scope { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public Guid? TableSessionId { get; set; }

    public Guid? TableId { get; set; }

    public Guid? OrderId { get; set; }

    public Guid? ReservationId { get; set; }

    public Guid? BillId { get; set; }

    public Guid? PaymentId { get; set; }

    public Guid? IngredientId { get; set; }

    public Guid? GoodsReceiptId { get; set; }

    public Guid? StockIssueId { get; set; }
}

namespace Shared.Common.Realtime;

public sealed class CashierStateEvent
{
    public Guid EventId { get; set; } = Guid.NewGuid();
    public Guid RestaurantId { get; set; }
    public string Scope { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public Guid? TableSessionId { get; set; }
    public Guid? OrderId { get; set; }
    public Guid? JointBillId { get; set; }
    public Guid? BillId { get; set; }
    public IReadOnlyList<Guid> TableSessionIds { get; set; } = [];
    public IReadOnlyList<Guid> TableIds { get; set; } = [];
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}

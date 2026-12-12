namespace Billing.DAL.Models;

public sealed class SessionItemCollectionDraft
{
    public Guid Id { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid TableSessionId { get; set; }
    public Guid CashShiftId { get; set; }
    public Guid CashierId { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public string Snapshot { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime? CancelledAt { get; set; }
}

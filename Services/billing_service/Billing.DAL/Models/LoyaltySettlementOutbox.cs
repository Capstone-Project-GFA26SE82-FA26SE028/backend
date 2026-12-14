namespace Billing.DAL.Models;

public sealed class LoyaltySettlementOutbox
{
    public Guid BillId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid CustomerId { get; set; }
    public decimal EligibleAmount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public int Attempts { get; set; }
    public Guid? ClaimToken { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? LastErrorCode { get; set; }
}

namespace Billing.DAL.Models;

public sealed class PaymentCollectionAttempt
{
    public Guid PaymentCollectionAttemptId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid? CashShiftId { get; set; }
    public Guid? CreatedByRef { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public Guid PaymentCollectionId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string MethodCode { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public string? VerificationSource { get; set; }
    public string? ReconciliationReason { get; set; }
    public decimal Amount { get; set; }
    public decimal? CashReceived { get; set; }
    public decimal? ChangeAmount { get; set; }
    public long? ProviderOrderCode { get; set; }
    public string? ProviderLinkId { get; set; }
    public string? ProviderTransactionId { get; set; }
    public string? CheckoutUrl { get; set; }
    public string? QrCode { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public PaymentCollection Collection { get; set; } = null!;
}

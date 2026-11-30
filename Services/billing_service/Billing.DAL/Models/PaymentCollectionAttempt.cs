namespace Billing.DAL.Models;

public sealed class PaymentCollectionAttempt
{
    public Guid PaymentCollectionAttemptId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid PaymentCollectionId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string MethodCode { get; set; } = "";
    public string Status { get; set; } = "Pending";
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

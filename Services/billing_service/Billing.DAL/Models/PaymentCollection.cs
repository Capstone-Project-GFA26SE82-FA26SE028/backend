namespace Billing.DAL.Models;

public sealed class PaymentCollection
{
    public Guid PaymentCollectionId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid CashShiftId { get; set; }
    public Guid CreatedByRef { get; set; }
    public Guid? PayerBillId { get; set; }
    public string Code { get; set; } = "";
    public string Status { get; set; } = "Draft";
    public string IdempotencyKey { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public ICollection<PaymentCollectionBill> Bills { get; set; } = new List<PaymentCollectionBill>();
    public ICollection<SponsoredItem> SponsoredItems { get; set; } = new List<SponsoredItem>();
    public ICollection<PaymentCollectionAttempt> Attempts { get; set; } = new List<PaymentCollectionAttempt>();
}

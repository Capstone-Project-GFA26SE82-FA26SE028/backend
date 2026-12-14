namespace Billing.DAL.Models;

public sealed class PaymentCollectionBill
{
    public Guid PaymentCollectionBillId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid PaymentCollectionId { get; set; }
    public Guid BillId { get; set; }
    public Guid? PaymentId { get; set; }
    public Payment? Payment { get; set; }
    public decimal SubTotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal ServiceAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string BillHash { get; set; } = "";
    public string BillNumber { get; set; } = "";
    public decimal RemainingBefore { get; set; }
    public PaymentCollection Collection { get; set; } = null!;
}

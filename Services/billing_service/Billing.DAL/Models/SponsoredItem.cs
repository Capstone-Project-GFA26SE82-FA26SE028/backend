namespace Billing.DAL.Models;

public sealed class SponsoredItem
{
    public Guid SponsoredItemId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid PaymentCollectionId { get; set; }
    public Guid BillLineId { get; set; }
    public decimal Quantity { get; set; }
    public decimal SubTotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal ServiceAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public PaymentCollection Collection { get; set; } = null!;
}

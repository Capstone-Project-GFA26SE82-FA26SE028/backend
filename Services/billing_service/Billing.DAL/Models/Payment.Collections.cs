namespace Billing.DAL.Models;

public partial class Payment
{
    public virtual PaymentCollectionBill? CollectionAllocation { get; set; }
}

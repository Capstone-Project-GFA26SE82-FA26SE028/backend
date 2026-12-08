namespace Billing.DAL.Models;

// The checkout records reserve sessions before the remote order lock is acquired.
// A retry resumes this durable operation instead of creating another invoice.
public sealed class JointBill
{
    public Guid JointBillId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid CashShiftId { get; set; }
    public Guid ActorUserRef { get; set; }
    public Guid PrimarySessionRef { get; set; }
    public Guid? BillId { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public string PlanJson { get; set; } = string.Empty;
    public string Status { get; set; } = "Preparing";
    public DateTime CreatedAt { get; set; }
    public DateTime? PrintedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
}

public partial class Bill
{
    public Guid? PrimarySessionRef { get; set; }
}

public partial class BillCheckout
{
    public Guid? JointBillId { get; set; }
}

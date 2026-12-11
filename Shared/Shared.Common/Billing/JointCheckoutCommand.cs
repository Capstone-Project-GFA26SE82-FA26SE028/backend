namespace Shared.Common.Billing;

public sealed class JointCheckoutCommand
{
    public Guid JointBillId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid? BillId { get; set; }
    public List<JointCheckoutMember> Members { get; set; } = [];
    public List<JointCheckoutReturnItem> Returns { get; set; } = [];
}

public sealed record JointCheckoutMember(Guid TableSessionId, Guid CheckoutId, string SourceHash);

public sealed record JointCheckoutReturnItem(Guid OrderItemId, int Quantity, string Reason);

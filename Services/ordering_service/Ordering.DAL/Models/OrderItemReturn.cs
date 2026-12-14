#nullable disable
using System;

namespace Ordering.DAL.Models;

public partial class OrderItemReturn
{
    public Guid OrderItemReturnId { get; set; }

    public Guid JointBillId { get; set; }

    public Guid CheckoutId { get; set; }

    public Guid OrderItemId { get; set; }

    public Guid TableSessionRef { get; set; }

    public int Quantity { get; set; }

    public string Reason { get; set; }

    public string Status { get; set; }

    public Guid? InventoryRestockId { get; set; }

    public bool InventoryRestocked { get; set; }

    public string SnapshotJson { get; set; }

    public Guid CreatedByRef { get; set; }

    public DateTime CreatedAt { get; set; }

    public Guid? ReversedByRef { get; set; }

    public DateTime? ReversedAt { get; set; }

    public virtual OrderItem OrderItem { get; set; }
}

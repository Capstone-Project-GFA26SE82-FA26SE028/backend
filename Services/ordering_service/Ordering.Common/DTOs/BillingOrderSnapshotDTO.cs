namespace Ordering.Common.DTOs;

public sealed class BillingOrderSnapshotDTO
{
    public Guid TableSessionId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid? CustomerRef { get; set; }
    public int PendingOrderCount { get; set; }
    public List<BillingOrderLineDTO> PendingItems { get; set; } = [];
    public List<BillingOrderLineDTO> Items { get; set; } = [];
}

public sealed class BillingOrderLineDTO
{
    public Guid OrderId { get; set; }
    public Guid OrderItemId { get; set; }
    public Guid ItemId { get; set; }
    public Guid OriginalTableId { get; set; }
    public Guid? ComboGroupId { get; set; }
    public string OrderStatus { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal? CogsSnapshot { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool IsReturnable { get; set; }
    public int PendingCancellationQuantity { get; set; }
    public int CommittedReturnQuantity { get; set; }
    public List<QuotedOptionDTO> Options { get; set; } = [];
}

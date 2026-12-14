namespace Billing.Common.DTOs;

public sealed class BillSourceDTO
{
    public Guid TableSessionId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid? CustomerRef { get; set; }
    public int PendingOrderCount { get; set; }
    public List<BillSourceLineDTO> PendingItems { get; set; } = [];
    public List<BillSourceLineDTO> Items { get; set; } = [];
}

public sealed class BillSourceLineDTO
{
    public string OrderStatus { get; set; } = string.Empty;
    public Guid OrderItemId { get; set; }
    public Guid OriginalTableId { get; set; }
    public Guid? ComboGroupId { get; set; }
    public int Quantity { get; set; }
    public decimal? CogsSnapshot { get; set; }
    public bool IsReturnable { get; set; }
    public int PendingCancellationQuantity { get; set; }
    public int CommittedReturnQuantity { get; set; }
    public int ReturnedQuantity { get; set; }
    public BillItemSnapshot Item { get; set; } = new();
}

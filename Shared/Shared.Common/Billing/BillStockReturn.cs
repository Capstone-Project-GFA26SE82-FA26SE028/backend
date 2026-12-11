namespace Shared.Common.Billing;

public sealed class BillStockReturnCommand
{
    public Guid BillId { get; set; }
    public Guid RestaurantId { get; set; }
    public List<BillStockReturnLine> Items { get; set; } = [];
}

public sealed class BillStockReturnLine
{
    public Guid OrderItemId { get; set; }
    public int OrderedQuantity { get; set; }
    public int ReturnedQuantity { get; set; }
    public bool RestoreStock { get; set; }
    public List<Guid> ActiveCookingTaskIds { get; set; } = [];
}

public sealed class BillStockReturnResult
{
    public Dictionary<Guid, decimal> RestoredCosts { get; set; } = [];
}

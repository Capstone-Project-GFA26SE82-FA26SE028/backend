namespace Inventory.DAL.Models;

public partial class StockMovement
{
    public Guid? KitchenTaskRef { get; set; }
    public decimal? CookingCostSnapshot { get; set; }

    public Guid? StockIssueId { get; set; }
}

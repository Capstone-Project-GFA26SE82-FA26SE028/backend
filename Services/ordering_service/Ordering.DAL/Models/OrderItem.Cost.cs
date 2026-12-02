namespace Ordering.DAL.Models;

public partial class OrderItem
{
    public decimal? GetCookingCost()
    {
        var portions = Quantity - CancelledQuantity;
        var cooked = KitchenTasks.Where(task => task.CookingAt.HasValue).ToArray();
        if (portions <= 0 || cooked.Length == 0
            || cooked.Any(task => task.CookingCostSnapshot is null or < 0)
            || cooked.Where(task => task.Status is "Cooking" or "Ready" or "Served").Sum(task => (long)task.Quantity) != portions)
        {
            return null;
        }

        var total = cooked.Sum(task => task.CookingCostSnapshot!.Value);
        return total <= 9999999999999999.99m ? total : null;
    }
}

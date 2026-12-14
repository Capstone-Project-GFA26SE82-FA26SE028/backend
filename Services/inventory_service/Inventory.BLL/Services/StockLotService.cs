using Inventory.BLL.Interfaces;
using Inventory.Common;
using Inventory.Common.DTOs;
using Inventory.DAL;
using Inventory.DAL.Repositories;

namespace Inventory.BLL.Services;

public sealed class StockLotService(StockLotRepository repository, IngredientRepository ingredients,
    IInventoryAccess access, InventoryTransaction transaction, TimeProvider clock)
{
    public async Task<PageDTO<StockLotDTO>> GetAll(Guid ingredientId, int page, int pageSize, CancellationToken ct)
    {
        await access.RequireAsync("Read", ct);
        InventoryValidation.Id(ingredientId);
        InventoryValidation.Page(page, pageSize);
        return await transaction.ExecuteAsync(async () =>
        {
            var ingredient = await ingredients.GetByIdAsync(ingredientId, ct)
                ?? throw new InventoryException(404, "Không tìm thấy nguyên liệu.");
            var lots = await repository.GetAllAsync(ingredientId, ct);
            var today = BusinessDate(clock);
            foreach (var lot in lots)
            {
                lot.ExpiryStatus = lot.ExpiryDate is null ? "Unknown"
                    : lot.ExpiryDate < today ? "Expired"
                    : lot.ExpiryDate.Value.DayNumber - today.DayNumber <= 7 ? "ExpiringSoon" : "Valid";
                lot.CanIssue = ingredient.IsActive && lot.RemainingQuantity > 0 && lot.ExpiryDate >= today;
            }
            return new PageDTO<StockLotDTO>
            {
                Items = lots.OrderByDescending(lot => lot.ReceivedAt)
                    .ThenBy(lot => lot.GoodsReceiptItemId)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToList(),
                TotalCount = lots.Count,
                Page = page,
                PageSize = pageSize
            };
        }, ct);
    }

    public async Task<List<(Guid IngredientId, decimal RemainingQuantity, decimal? WeightedUnitCost)>> GetCostBasis(
        Guid[] ingredientIds, CancellationToken ct)
    {
        await access.RequireAsync("ManageIngredients", ct);
        if (ingredientIds.Length is < 1 or > 100 || ingredientIds.Any(id => id == Guid.Empty))
        {
            throw new InventoryException(400, "Cần từ 1 đến 100 mã nguyên liệu hợp lệ.");
        }

        return await transaction.ExecuteAsync(async () =>
        {
            var active = await ingredients.GetByIdsAsync(ingredientIds, ct);
            var lots = await repository.GetForIngredientsAsync(active.Where(item => item.IsActive)
                .Select(item => item.IngredientId).ToArray(), ct);
            var today = BusinessDate(clock);
            var result = new List<(Guid, decimal, decimal?)>();
            foreach (var group in lots.GroupBy(lot => lot.IngredientId))
            {
                var usable = group.Where(lot => lot.RemainingQuantity > 0 && lot.ExpiryDate >= today).ToArray();
                var remaining = usable.Sum(lot => lot.RemainingQuantity);
                decimal? cost = null;
                if (remaining > 0 && !group.Any(lot => lot.RemainingQuantity < 0)
                    && usable.All(lot => lot.PurchaseAmount >= 0 && lot.ReceivedQuantity > 0))
                {
                    cost = usable.Sum(lot => (lot.RemainingQuantity / remaining)
                        * (lot.PurchaseAmount!.Value / lot.ReceivedQuantity));
                }

                result.Add((group.Key, remaining, cost));
            }

            return result;
        }, ct);
    }

    public static DateOnly BusinessDate(TimeProvider clock)
    {
        return DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);
    }
}

using Inventory.Common.DTOs;
using Inventory.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace Inventory.DAL.Repositories;

public sealed class StockLotRepository(InventoryDbContext db)
{
    public Task<List<StockLotDTO>> GetAllAsync(Guid ingredientId, CancellationToken ct)
    {
        return GetForIngredientsAsync([ingredientId], ct);
    }

    public async Task<List<StockLotDTO>> GetForIngredientsAsync(Guid[] ingredientIds, CancellationToken ct)
    {
        var rows = await db.GoodsReceiptItems.AsNoTracking()
            .Where(x => ingredientIds.Contains(x.IngredientId) && x.GoodsReceipt.Status == "Confirmed")
            .Select(x => new
            {
                x.GoodsReceiptItemId,
                x.GoodsReceipt.ReceiptCode,
                x.IngredientId,
                x.ExpiryDate,
                x.ReceivedQuantity,
                x.PurchaseAmount,
                ReceivedAt = x.GoodsReceipt.ConfirmAt ?? x.GoodsReceipt.CreatedAt,
                Changes = x.StockMovements.Where(m => m.MovementType != "Receipt").Select(m => m.QuantityChange).ToList()
            }).ToListAsync(ct);
        return rows.Select(x => new StockLotDTO
        {
            GoodsReceiptItemId = x.GoodsReceiptItemId,
            ReceiptCode = x.ReceiptCode,
            IngredientId = x.IngredientId,
            ExpiryDate = x.ExpiryDate,
            ReceivedAt = x.ReceivedAt,
            ReceivedQuantity = x.ReceivedQuantity,
            PurchaseAmount = x.PurchaseAmount,
            RemainingQuantity = x.ReceivedQuantity + x.Changes.Sum()
        }).OrderBy(x => x.ReceivedAt).ThenBy(x => x.GoodsReceiptItemId).ToList();
    }
}

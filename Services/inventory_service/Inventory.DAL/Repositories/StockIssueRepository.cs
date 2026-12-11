using Inventory.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace Inventory.DAL.Repositories;

public sealed class StockIssueRepository(InventoryDbContext db)
{
    public Task<StockIssue?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        return db.Set<StockIssue>()
            .Include(x => x.Movements)
                .ThenInclude(m => m.GoodsReceiptItem)
                    .ThenInclude(item => item.GoodsReceipt)
            .SingleOrDefaultAsync(x => x.StockIssueId == id, ct);
    }

    public Task<List<StockMovement>> GetCookingMovementsAsync(Guid[] taskIds, CancellationToken ct)
    {
        return db.StockMovements.AsNoTracking()
            .Where(x => x.KitchenTaskRef.HasValue && taskIds.Contains(x.KitchenTaskRef.Value) && x.MovementType == "Cooking")
            .ToListAsync(ct);
    }

    public Task<List<StockMovement>> GetTaskReturnEligibleMovementsAsync(Guid[] taskIds, CancellationToken ct)
    {
        return db.StockMovements.AsNoTracking()
            .Include(x => x.GoodsReceiptItem)
                .ThenInclude(item => item!.GoodsReceipt)
            .Where(x => x.KitchenTaskRef.HasValue
                && taskIds.Contains(x.KitchenTaskRef.Value)
                && (x.MovementType == "Cooking" || x.MovementType == "Return" || x.MovementType == "ReturnReversal"))
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.StockMovementId)
            .ToListAsync(ct);
    }

    public Guid? GetRestaurantId(StockIssue issue)
    {
        return db.Entry(issue).Property<Guid?>("RestaurantId").CurrentValue;
    }

    public async Task CreateAsync(StockIssue issue, CancellationToken ct)
    {
        await db.Set<StockIssue>().AddAsync(issue, ct);
    }
}

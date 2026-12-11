using Inventory.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace Inventory.DAL.Repositories;

public sealed class BillStockReturnRepository(InventoryDbContext db)
{
    public Task<StockIssue?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        return db.StockIssues.Include(value => value.Movements).SingleOrDefaultAsync(value => value.StockIssueId == id, ct);
    }

    public Task<List<StockMovement>> GetSourceAsync(Guid[] ids, CancellationToken ct)
    {
        return db.StockMovements.AsNoTracking().Where(value => value.MovementType == "Cooking"
            && value.OrderItemRef.HasValue && ids.Contains(value.OrderItemRef.Value)).ToListAsync(ct);
    }

    public void Add(StockIssue value)
    {
        db.StockIssues.Add(value);
    }
}

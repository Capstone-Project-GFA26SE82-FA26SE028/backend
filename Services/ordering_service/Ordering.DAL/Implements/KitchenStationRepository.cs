using Microsoft.EntityFrameworkCore;
using Ordering.DAL.Interfaces;
using Ordering.DAL.Models;

namespace Ordering.DAL.Implements;

public sealed class KitchenStationRepository(OrderingDbContext db) : IKitchenStationRepository
{
    public async Task<(List<KitchenStation> Items, int Total)> GetPageAsync(
        int page, int pageSize, string? search, bool? isActive, CancellationToken ct, Guid? assignedUserId = null)
    {
        var query = db.KitchenStations.AsNoTracking();
        if (assignedUserId.HasValue)
        {
            query = query.Where(station =>
                db.KitchenAssignments.Any(assignment =>
                    assignment.KitchenStationId == station.KitchenStationId
                    && assignment.UserRef == assignedUserId.Value));
        }
        if (isActive.HasValue)
        {
            query = query.Where(station => station.IsActive == isActive.Value);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(station => station.KitchenStationCode.Contains(search)
                || station.KitchenStationName.Contains(search));
        }
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(station => station.CreatedAt)
            .ThenByDescending(station => station.KitchenStationId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return (items, total);
    }

    public Task<KitchenStation?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        return db.KitchenStations.SingleOrDefaultAsync(station => station.KitchenStationId == id, ct);
    }

    public Task<bool> IsUserAssignedAsync(Guid stationId, Guid userId, CancellationToken ct)
    {
        return db.KitchenAssignments.AnyAsync(
            assignment => assignment.KitchenStationId == stationId && assignment.UserRef == userId,
            ct);
    }

    public Task<bool> CodeExistsAsync(string code, Guid excludedId, CancellationToken ct)
    {
        return db.KitchenStations.AnyAsync(station => station.KitchenStationId != excludedId
            && station.KitchenStationCode.ToUpper() == code, ct);
    }

    public async Task CreateAsync(KitchenStation station, CancellationToken ct)
    {
        await db.KitchenStations.AddAsync(station, ct);
    }
}

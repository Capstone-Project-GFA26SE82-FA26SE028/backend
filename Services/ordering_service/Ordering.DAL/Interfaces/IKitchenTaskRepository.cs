using Ordering.DAL.Models;

namespace Ordering.DAL.Interfaces;

public interface IKitchenTaskRepository
{
    void SetOnlineRestaurantScope(IReadOnlyList<Guid> restaurantIds);

    Task<Guid?> GetOnlyActiveStationAsync(CancellationToken ct);

    Task<bool> IsStationActiveAsync(Guid stationId, CancellationToken ct);

    void Create(KitchenTask task);

    Task<List<Guid>> GetAssignedStationIdsAsync(Guid userId, CancellationToken ct);

    Task<List<Guid>> GetSessionIdsAsync(IEnumerable<Guid> ids, CancellationToken ct);

    Task<(List<KitchenTask> Items, int Total)> GetPageAsync(
        int page,
        int pageSize,
        Guid? stationId,
        string? status,
        Guid? orderId,
        Guid? sessionId,
        CancellationToken ct,
        IReadOnlyCollection<Guid>? allowedStationIds = null);

    Task<KitchenTask?> GetByIdAsync(Guid id, CancellationToken ct);

    Task<KitchenTask?> GetByIdForUpdateAsync(Guid id, CancellationToken ct);

    Task<(int Pending, int Cooking, int Ready, double AvgCookingMinutes)> GetSummaryAsync(
        Guid? stationId,
        CancellationToken ct,
        IReadOnlyCollection<Guid>? allowedStationIds = null);

    Task<List<KitchenTask>> GetPendingForBatchesAsync(
        Guid? stationId,
        CancellationToken ct,
        IReadOnlyCollection<Guid>? allowedStationIds = null);

    Task<List<KitchenTask>> GetByIdsForUpdateAsync(IEnumerable<Guid> ids, CancellationToken ct);

    Task<List<KitchenTask>> GetHoldTasksAsync(Guid sessionId, Guid? orderId, CancellationToken ct);
}

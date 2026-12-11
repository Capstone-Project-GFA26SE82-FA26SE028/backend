using Ordering.DAL.Models;
using Ordering.Common.DTOs;

namespace Ordering.DAL.Interfaces;

public interface IOrderRepository
{
    Task<List<OrderReportSnapshotDTO>> GetReportItemsByLinesAsync(Guid restaurantId, Guid[] lineIds, CancellationToken ct)
    {
        return Task.FromResult(new List<OrderReportSnapshotDTO>());
    }

    Task<List<PopularItemStatDTO>> GetPopularItemsAsync(Guid restaurantId, DateTime sinceUtc, int limit, CancellationToken ct)
    {
        return Task.FromResult(new List<PopularItemStatDTO>());
    }

    Task<List<PopularItemStatDTO>> GetCustomerFavoriteItemsAsync(Guid restaurantId, Guid? customerUserId, Guid? customerRef, DateTime sinceUtc, int limit, CancellationToken ct)
    {
        return Task.FromResult(new List<PopularItemStatDTO>());
    }

    Task<List<Order>> GetForTransferAsync(Guid sessionId, CancellationToken ct);

    Task<List<OrderReportSnapshotDTO>> GetReportItemsAsync(Guid restaurantId, Guid[] orderIds, CancellationToken ct);

    Task<List<OrderReportChannelDTO>> GetReportChannelsAsync(Guid restaurantId, Guid[] orderIds, CancellationToken ct);
    Task<List<Order>> GetForBillingAsync(Guid sessionId, CancellationToken ct);

    Task<Order?> GetByIdAsync(Guid id, CancellationToken ct);

    Task<Order?> GetByKeyAsync(string key, CancellationToken ct);

    Task<List<Order>> GetAllAsync(Guid sessionId, string? guestScope, int page, int pageSize, CancellationToken ct);

    Task<List<Order>> GetTakeawayAsync(Guid restaurantId, Guid? customerId, string? status, int page, int pageSize, CancellationToken ct);

    Task<(List<Order> Items, int TotalCount)> GetCustomerTakeawayAsync(Guid customerId, string? status,
        int page, int pageSize, CancellationToken ct);

    Task<List<Order>> GetOnlinePendingAsync(CancellationToken ct);

    void Create(Order order);

    void SetOriginalVersion(Order order, byte[] version);
}

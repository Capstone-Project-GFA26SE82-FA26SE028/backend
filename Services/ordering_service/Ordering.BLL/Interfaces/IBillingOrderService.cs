using Ordering.Common.DTOs;

namespace Ordering.BLL.Interfaces;

public interface IBillingOrderService
{
    Task<IReadOnlyList<OrderReportSnapshotDTO>> GetReportItemsByLines(Guid restaurantId, Guid[] lineIds, CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<OrderReportSnapshotDTO>>([]);
    }

    Task<IReadOnlyList<OrderReportSnapshotDTO>> GetReportItems(Guid restaurantId, Guid[] orderIds, CancellationToken ct);

    Task<IReadOnlyList<OrderReportChannelDTO>> GetReportChannels(Guid restaurantId, Guid[] orderIds, CancellationToken ct);

    Task<BillingOrderSnapshotDTO> GetBySession(Guid sessionId, CancellationToken ct);

    Task<BillingOrderSnapshotDTO> GetBySession(Guid sessionId, Guid? jointBillId, CancellationToken ct)
    {
        return GetBySession(sessionId, ct);
    }

    Task<BillingOrderSnapshotDTO> GetForRestaurant(Guid sessionId, Guid restaurantId, CancellationToken ct);

    Task<BillingOrderSnapshotDTO> GetForRestaurant(Guid sessionId, Guid restaurantId, Guid? jointBillId, CancellationToken ct)
    {
        return GetForRestaurant(sessionId, restaurantId, ct);
    }
}

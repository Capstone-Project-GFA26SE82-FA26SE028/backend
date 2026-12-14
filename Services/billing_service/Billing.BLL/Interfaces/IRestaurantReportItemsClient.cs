using Billing.Common.DTOs;

namespace Billing.BLL.Interfaces;

public interface IRestaurantReportItemsClient
{
    Task<IReadOnlyDictionary<Guid, ReportOrderSnapshotDTO>> GetItemsByLinesAsync(Guid restaurantId, Guid[] lineIds, CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyDictionary<Guid, ReportOrderSnapshotDTO>>(new Dictionary<Guid, ReportOrderSnapshotDTO>());
    }

    Task<IReadOnlyDictionary<Guid, ReportOrderSnapshotDTO>> GetItemsAsync(Guid restaurantId, Guid[] orderIds, CancellationToken ct);
}

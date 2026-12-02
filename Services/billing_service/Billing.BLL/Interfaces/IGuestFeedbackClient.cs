using Billing.Common.DTOs;

namespace Billing.BLL.Interfaces;

public interface IGuestFeedbackClient
{
    Task<IReadOnlyDictionary<Guid, GuestFeedbackOrderStatusDTO>> GetOrderStatusesAsync(
        Guid restaurantId,
        IReadOnlyList<Guid> orderRefs,
        CancellationToken ct);

    Task<GuestFeedbackAccessDTO> CreateAccessAsync(Guid restaurantId, Guid orderRef, CancellationToken ct);
}

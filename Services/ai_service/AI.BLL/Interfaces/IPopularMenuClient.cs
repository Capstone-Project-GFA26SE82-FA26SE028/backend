using AI.Common.DTOs;

namespace AI.BLL.Interfaces;

public interface IPopularMenuClient
{
    Task<IReadOnlyList<PopularMenuItemDTO>> GetPopularItemsAsync(GuestContext guest, Guid restaurantId, int limit, int days, CancellationToken ct);
}

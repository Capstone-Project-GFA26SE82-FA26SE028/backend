using AI.Common.DTOs;

namespace AI.BLL.Interfaces;

public interface IPopularMenuClient
{
    Task<PopularMenuContextDTO> GetMenuInsightsAsync(GuestContext guest, VerifiedGuest verifiedGuest, int limit, int days, CancellationToken ct);
}

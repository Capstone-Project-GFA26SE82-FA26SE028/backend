using Shared.Common.DTOs;
using Identity.Common.DTOs;

namespace Identity.BLL.Interfaces;

public interface IAuditLogService
{
    Task<ResponseDTO> GetAll(Guid actorId, int page, int pageSize, Guid? userId, CancellationToken ct, Identity.Common.DTOs.AuditLogFilter? filter = null);

    Task<IReadOnlyDictionary<Guid, string>?> GetActivityStaffNames(
        Guid actorId, Guid restaurantId, Guid[] userIds, CancellationToken ct);
}

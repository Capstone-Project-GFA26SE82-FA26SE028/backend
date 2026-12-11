using Billing.Common.DTOs;

namespace Billing.BLL.Interfaces;

public interface IBillSourceClient
{
    Task<BillSourceDTO> GetBySessionAsync(Guid sessionId, CancellationToken ct);

    Task<BillSourceDTO> GetBySessionAsync(Guid sessionId, Guid? jointBillId, CancellationToken ct)
    {
        return GetBySessionAsync(sessionId, ct);
    }
}

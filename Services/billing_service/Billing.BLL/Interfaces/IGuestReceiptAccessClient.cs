using Billing.Common.DTOs;

namespace Billing.BLL.Interfaces;

public interface IGuestReceiptAccessClient
{
    Task<GuestReceiptAccessDTO> VerifyAsync(Guid sessionId, string guestToken, CancellationToken ct);
}

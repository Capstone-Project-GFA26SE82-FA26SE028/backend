using Billing.Common.DTOs;

namespace Billing.BLL.Interfaces;

public interface IGuestReceiptService
{
    Task<GuestReceiptDTO> GetReceipt(GuestReceiptAccessDTO access, CancellationToken ct);

    Task<GuestFeedbackAccessDTO> CreateFeedbackAccess(GuestReceiptAccessDTO access, Guid orderRef, CancellationToken ct);
}

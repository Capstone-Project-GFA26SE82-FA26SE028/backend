using Billing.DAL.Models;

namespace Billing.DAL.Interfaces;

public interface IJointBillRepository
{
    Task<JointBill?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<JointBill?> GetByBillAsync(Guid billId, CancellationToken ct);
    Task<IReadOnlyList<BillCheckout>> GetCheckoutsAsync(Guid id, CancellationToken ct);
    void Add(JointBill value);
}

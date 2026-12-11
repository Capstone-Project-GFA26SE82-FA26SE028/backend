using Shared.Common.Billing;

namespace Billing.BLL.Interfaces;

public interface IBillReturnInventoryClient
{
    Task<BillStockReturnResult> CommitAsync(BillStockReturnCommand request, CancellationToken ct);
    Task ReverseAsync(BillStockReturnCommand request, CancellationToken ct);
}

using Billing.Common.DTOs;

namespace Billing.BLL.Interfaces;

public interface IPaymentCollectionService
{
    Task<PaymentCollectionPreview> Preview(Guid restaurantId, PaymentCollectionRequest request, CancellationToken ct);
    Task<PaymentCollectionResult> Create(Guid restaurantId, string key, PaymentCollectionRequest request, CancellationToken ct);
    Task<PaymentCollectionResult> GetById(Guid restaurantId, Guid id, CancellationToken ct);
    Task<BillPaymentCollectionsDTO> GetByBill(Guid restaurantId, Guid billId, CancellationToken ct);
    Task<PaymentCollectionResult> Cancel(Guid restaurantId, Guid id, CancellationToken ct);
}

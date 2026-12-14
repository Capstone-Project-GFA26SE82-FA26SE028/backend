using Billing.Common.DTOs;

namespace Billing.BLL.Interfaces;

public interface IPaymentCollectionPaymentService
{
    Task<PaymentCollectionResult> PayCash(Guid restaurantId, Guid id, string key, CollectionPaymentRequest request, CancellationToken ct);
    Task<PaymentCollectionResult> CreatePayOs(Guid restaurantId, Guid id, string key, CollectionPaymentRequest request, CancellationToken ct);
    Task<PaymentCollectionResult> Reconcile(Guid restaurantId, Guid id, bool cancelQr, CancellationToken ct);
    Task<bool> ProcessWebhook(string payload, CancellationToken ct);
    Task SynchronizePending(Guid id, CancellationToken ct);
}

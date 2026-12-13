using Billing.Common.DTOs;
using Shared.Common.Billing;

namespace Billing.BLL.Interfaces;

public interface IJointBillService
{
    Task<JointBillResult> CreateItemCollection(Guid restaurantId, Guid id, JointBillRequest request, CancellationToken ct);
    Task<JointBillResult> CancelItemCollection(Guid restaurantId, Guid id, JointBillRequest request, CancellationToken ct);
    Task<JointBillResult> Preview(Guid restaurantId, JointBillRequest request, CancellationToken ct);
    Task<JointBillResult> Create(Guid restaurantId, Guid id, JointBillRequest request, CancellationToken ct);
    Task<JointBillResult> GetById(Guid restaurantId, Guid id, CancellationToken ct);
    Task<JointBillResult> Print(Guid restaurantId, Guid id, CancellationToken ct);
    Task<JointBillResult> Recall(Guid restaurantId, Guid id, CancellationToken ct);
    Task<JointBillResult> Cancel(Guid restaurantId, Guid id, CancellationToken ct);
}

public interface IJointCheckoutSourceClient
{
    Task FreezeAsync(JointCheckoutCommand command, CancellationToken ct);
    Task ReleaseAsync(JointCheckoutCommand command, CancellationToken ct);
    Task BindAsync(JointCheckoutCommand command, CancellationToken ct);
}

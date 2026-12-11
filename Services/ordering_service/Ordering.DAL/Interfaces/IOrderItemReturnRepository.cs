using Ordering.DAL.Models;

namespace Ordering.DAL.Interfaces;

public interface IOrderItemReturnRepository
{
    Task<List<OrderItemReturn>> GetByJointBillIdAsync(Guid jointBillId, CancellationToken ct);

    Task<List<OrderItemReturn>> GetCommittedByJointBillIdAsync(Guid jointBillId, CancellationToken ct);

    void Add(OrderItemReturn value);
}

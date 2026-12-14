using Microsoft.EntityFrameworkCore;
using Ordering.DAL.Interfaces;
using Ordering.DAL.Models;

namespace Ordering.DAL.Implements;

public sealed class OrderItemReturnRepository(OrderingDbContext db) : IOrderItemReturnRepository
{
    public Task<List<OrderItemReturn>> GetByJointBillIdAsync(Guid jointBillId, CancellationToken ct)
    {
        return db.OrderItemReturns
            .Where(value => value.JointBillId == jointBillId)
            .OrderBy(value => value.OrderItemId)
            .ToListAsync(ct);
    }

    public Task<List<OrderItemReturn>> GetCommittedByJointBillIdAsync(Guid jointBillId, CancellationToken ct)
    {
        return db.OrderItemReturns
            .Where(value => value.JointBillId == jointBillId && value.Status == "Committed")
            .OrderBy(value => value.OrderItemId)
            .ToListAsync(ct);
    }

    public void Add(OrderItemReturn value)
    {
        db.OrderItemReturns.Add(value);
    }
}

using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace Billing.DAL.Implements;

public sealed class JointBillRepository(BillingDbContext db) : IJointBillRepository
{
    public async Task<JointBill?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var tracked = db.ChangeTracker.Entries<JointBill>().FirstOrDefault(value => value.Entity.JointBillId == id);
        if (tracked is not null && tracked.State != EntityState.Added)
        {
            await tracked.ReloadAsync(ct);
        }

        return await db.Set<JointBill>().SingleOrDefaultAsync(value => value.JointBillId == id, ct);
    }

    public Task<JointBill?> GetByBillAsync(Guid billId, CancellationToken ct)
    {
        return db.Set<JointBill>().SingleOrDefaultAsync(value => value.BillId == billId, ct);
    }

    public async Task<IReadOnlyList<BillCheckout>> GetCheckoutsAsync(Guid id, CancellationToken ct)
    {
        return await db.BillCheckouts.Where(value => value.JointBillId == id)
            .OrderBy(value => value.TableSessionRef).ToArrayAsync(ct);
    }

    public void Add(JointBill value)
    {
        db.Set<JointBill>().Add(value);
    }
}

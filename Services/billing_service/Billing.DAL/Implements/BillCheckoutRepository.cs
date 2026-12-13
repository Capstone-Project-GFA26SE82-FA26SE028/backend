using System.Linq.Expressions;
using Billing.Common.DTOs;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;

namespace Billing.DAL.Implements;

public sealed class BillCheckoutRepository(BillingDbContext db) : IBillCheckoutRepository
{
    public Task<BillCheckout?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        foreach (var entry in db.ChangeTracker.Entries<BillCheckout>().Where(entry => entry.Entity.CheckoutId == id).ToArray())
        {
            entry.State = EntityState.Detached;
        }

        return db.BillCheckouts.SingleOrDefaultAsync(value => value.CheckoutId == id, ct);
    }

    public Task<BillCheckout?> GetActiveAsync(Guid sessionId, CancellationToken ct)
    {
        return db.BillCheckouts.AsNoTracking().SingleOrDefaultAsync(value => value.TableSessionRef == sessionId && value.ReleasedAt == null, ct);
    }

    public Task<Guid?> GetBillIdAsync(Guid sessionId, CancellationToken ct)
    {
        return db.BillLines.Where(line => line.TableSessionRef == sessionId && line.Bill.Status != "Cancelled" && !line.Bill.BillNumber.StartsWith("SPL-"))
            .Select(line => (Guid?)line.BillId).Distinct().SingleOrDefaultAsync(ct);
    }

    public async Task<bool> HasPaymentOrFinalBillAsync(Guid sessionId, CancellationToken ct, Expression<Func<Payment, bool>>? blocking = null)
    {
        return await db.Bills.AnyAsync(bill => !bill.BillNumber.StartsWith("SPL-") && bill.BillLines.Any(line => line.TableSessionRef == sessionId)
            && ((bill.Status != "Unpaid" && bill.Status != "Cancelled") || bill.PaidAt.HasValue), ct)
            || await db.Payments.Where(blocking ?? (value => true))
                .AnyAsync(value => !value.Bill.BillNumber.StartsWith("SPL-") && value.Bill.BillLines.Any(line => line.TableSessionRef == sessionId), ct);
    }

    public async Task<IReadOnlyList<PaymentSubmissionDTO>> GetIncomingCandidatesAsync(Guid restaurantId,
        Guid cashRegisterId, CancellationToken ct)
    {
        var unpaid = db.Bills.AsNoTracking().Where(bill => bill.RestaurantId == restaurantId
            && !bill.BillNumber.StartsWith("SPL-") && bill.PrimarySessionRef == null && bill.Status == "Unpaid" && bill.PaidAt == null);
        var active = db.BillCheckouts.AsNoTracking().Where(checkout => checkout.ReleasedAt == null
            && checkout.Status != "Paid" && checkout.Status != "ReleasePending");
        var routed = active.Where(checkout => checkout.CashRegisterId == cashRegisterId
            && checkout.SubmittedAt != null && checkout.BillId == null && checkout.JointBillId == null)
            .Select(checkout => new
            {
                CheckoutId = (Guid?)checkout.CheckoutId,
                TableSessionId = checkout.TableSessionRef,
                BillId = (Guid?)null,
                checkout.SubmittedAt,
                checkout.Status,
                BillCode = (string?)null,
                TotalAmount = (decimal?)null
            });

        // Older bills have no queue metadata. The bill's restaurant and single table session
        // determine which register can pick it up. Historical payment/shift records stay intact.
        var unpaidSessions = (from line in db.BillLines
            join bill in unpaid on line.BillId equals bill.BillId
            where !bill.BillLines.Any(other => other.TableSessionRef != line.TableSessionRef)
            select new { bill.BillId, TableSessionId = line.TableSessionRef, bill.BillNumber, bill.TotalAmount }).Distinct();
        var bills = from bill in unpaidSessions
            from checkout in active.Where(value => value.TableSessionRef == bill.TableSessionId
                && (value.BillId == bill.BillId || (value.BillId == null && value.CashRegisterId == cashRegisterId))
                && (value.CashRegisterId == null || value.CashRegisterId == cashRegisterId)).DefaultIfEmpty()
            select new
            {
                CheckoutId = checkout == null ? (Guid?)null : checkout.CheckoutId,
                bill.TableSessionId,
                BillId = (Guid?)bill.BillId,
                SubmittedAt = checkout == null ? (DateTime?)null : checkout.SubmittedAt,
                Status = checkout == null ? "Unpaid" : checkout.Status,
                BillCode = (string?)bill.BillNumber,
                TotalAmount = (decimal?)bill.TotalAmount
            };

        var queue = bills.Concat(routed.Where(row => !bills.Any(bill => bill.CheckoutId == row.CheckoutId)));
        var rows = await queue.OrderBy(row => row.SubmittedAt).ThenBy(row => row.TableSessionId)
            .ThenBy(row => row.CheckoutId).ThenBy(row => row.BillId).ToListAsync(ct);
        var ordinary = rows.Select(row => new PaymentSubmissionDTO(row.CheckoutId, row.TableSessionId, cashRegisterId,
            row.SubmittedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(row.SubmittedAt.Value, DateTimeKind.Utc)) : null,
            row.Status, row.BillId)
        {
            BillCode = row.BillCode,
            TotalAmount = row.TotalAmount
        }).ToArray();
        return ordinary.Concat(await GetJointCandidatesAsync(restaurantId, cashRegisterId, null, ct))
            .OrderBy(row => row.SubmittedAt).ThenBy(row => row.TableSessionId).ToArray();
    }

    public async Task<IReadOnlyList<PaymentSubmissionDTO>> GetPaidCandidatesAsync(Guid restaurantId,
        Guid cashRegisterId, Guid cashShiftId, CancellationToken ct)
    {
        var bills = from bill in db.Bills.AsNoTracking()
            where bill.RestaurantId == restaurantId && bill.PrimarySessionRef == null && bill.Status == "Paid" && bill.PaidAt != null
                && bill.Payments.Any(payment => payment.Status == "Paid" && payment.PaidAt != null
                    && payment.CashShiftId == cashShiftId)
            from line in bill.BillLines
            where !bill.BillLines.Any(other => other.TableSessionRef != line.TableSessionRef)
            select new { bill.BillId, bill.BillNumber, bill.TotalAmount, bill.PaidAt, TableSessionId = line.TableSessionRef };
        var query = from bill in bills.Distinct()
            from checkout in db.BillCheckouts.Where(value => value.BillId == bill.BillId
                && value.TableSessionRef == bill.TableSessionId && value.Status == "Paid")
                .OrderByDescending(value => value.CreatedAt).ThenBy(value => value.CheckoutId).Take(1).DefaultIfEmpty()
            orderby bill.PaidAt descending, bill.BillId
            select new
            {
                bill.BillId,
                bill.BillNumber,
                bill.TotalAmount,
                bill.PaidAt,
                bill.TableSessionId,
                CheckoutId = checkout == null ? (Guid?)null : checkout.CheckoutId,
                SubmittedAt = checkout == null ? (DateTime?)null : checkout.SubmittedAt
            };
        var rows = await query.ToListAsync(ct);
        var ordinary = rows.Select(row => new PaymentSubmissionDTO(row.CheckoutId, row.TableSessionId, cashRegisterId,
            row.SubmittedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(row.SubmittedAt.Value, DateTimeKind.Utc)) : null,
            "Paid", row.BillId)
        {
            BillCode = row.BillNumber,
            TotalAmount = row.TotalAmount,
            PaidAt = new DateTimeOffset(DateTime.SpecifyKind(row.PaidAt!.Value, DateTimeKind.Utc))
        }).ToArray();
        return ordinary.Concat(await GetJointCandidatesAsync(restaurantId, cashRegisterId, cashShiftId, ct))
            .OrderByDescending(row => row.PaidAt).ThenBy(row => row.BillId).ToArray();
    }

    private async Task<IReadOnlyList<PaymentSubmissionDTO>> GetJointCandidatesAsync(Guid restaurantId,
        Guid registerId, Guid? paidShiftId, CancellationToken ct)
    {
        var found = await (from operation in db.Set<JointBill>().AsNoTracking()
            join shift in db.CashShifts on operation.CashShiftId equals shift.CashShiftId
            join stored in db.Bills on operation.BillId equals stored.BillId into joined
            from bill in joined.DefaultIfEmpty()
            where operation.RestaurantId == restaurantId && shift.CashRegisterId == registerId
                && operation.Status != "Cancelled"
                && (paidShiftId.HasValue ? bill != null && bill.Status == "Paid" && operation.CashShiftId == paidShiftId
                    : bill == null || bill.Status != "Paid")
            select new { Group = operation, Bill = bill }).ToListAsync(ct);
        var ids = found.Select(value => value.Group.JointBillId).ToArray();
        var members = await db.BillCheckouts.AsNoTracking().Where(value => value.JointBillId.HasValue
            && ids.Contains(value.JointBillId.Value)).ToArrayAsync(ct);
        return found.Select(value => new PaymentSubmissionDTO(value.Group.JointBillId,
            value.Group.PrimarySessionRef, registerId, new DateTimeOffset(DateTime.SpecifyKind(value.Group.CreatedAt, DateTimeKind.Utc)),
            value.Bill?.Status == "Paid" ? "Paid" : members.First(item => item.CheckoutId == value.Group.JointBillId).Status,
            value.Group.BillId)
        {
            JointBillId = value.Group.JointBillId,
            TableSessionIds = members.Where(item => item.JointBillId == value.Group.JointBillId)
                .OrderBy(item => item.TableSessionRef == value.Group.PrimarySessionRef ? 0 : 1)
                .ThenBy(item => item.TableSessionRef).Select(item => item.TableSessionRef).ToArray(),
            BillCode = value.Bill?.BillNumber,
            TotalAmount = value.Bill?.TotalAmount,
            PaidAt = value.Bill?.PaidAt is DateTime paidAt
                ? new DateTimeOffset(DateTime.SpecifyKind(paidAt, DateTimeKind.Utc)) : null
        }).ToArray();
    }

    public async Task<IReadOnlyList<Guid>> GetPaidSessionIdsAsync(Guid billId, CancellationToken ct)
    {
        return await db.BillCheckouts.AsNoTracking().Where(value => value.BillId == billId
                && value.Status == "Paid" && value.ReleasedAt == null)
            .Select(value => value.TableSessionRef).Distinct().OrderBy(value => value).ToArrayAsync(ct);
    }

    public async Task MarkBillPaidAsync(Guid billId, CancellationToken ct)
    {
        var values = await db.BillCheckouts.Where(value => value.BillId == billId
            && value.JointBillId != null && value.ReleasedAt == null).ToArrayAsync(ct);
        foreach (var value in values)
        {
            value.Status = "Paid";
        }
    }

    public void Add(BillCheckout value)
    {
        db.BillCheckouts.Add(value);
    }

    public async Task ReleaseBareSubmittedAsync(Guid sessionId, Guid cashRegisterId, DateTime releasedAt, CancellationToken ct)
    {
        var submitted = await db.BillCheckouts
            .Where(value => value.TableSessionRef == sessionId && value.ReleasedAt == null
                && value.Status == "Submitted" && value.JointBillId == null && value.BillId == null && value.PreparedAt == null)
            .SingleOrDefaultAsync(ct);
        if (submitted is null)
        {
            return;
        }

        if (submitted.CashRegisterId.HasValue && submitted.CashRegisterId.Value != cashRegisterId)
        {
            throw new Billing.Common.Exceptions.BillingException(409, "Phiên đã thuộc quầy thu ngân khác.", "SessionReserved");
        }

        submitted.Status = "Released";
        submitted.ReleasedAt = releasedAt;
        await db.SaveChangesAsync(ct);
    }
}

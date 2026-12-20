using Microsoft.EntityFrameworkCore;
using Shared.Common.Realtime;
using Shared.Persistence.Notifications;

namespace Billing.DAL.Models;

public partial class BillingDbContext
{
    private async Task CaptureCashierRealtime(CancellationToken ct)
    {
        foreach (var entry in ChangeTracker.Entries<SessionItemCollectionDraft>().Where(value =>
            value.State == EntityState.Modified && value.Property(draft => draft.PaidAt).IsModified
            && value.Entity.PaidAt.HasValue).ToArray())
        {
            var draft = entry.Entity;
            CashierRealtimeOutbox.Enqueue(this, new CashierStateEvent
            {
                RestaurantId = draft.RestaurantId,
                Scope = "billing",
                Action = "split_bill_paid",
                BillId = draft.Id,
                TableSessionId = draft.TableSessionId,
                TableSessionIds = [draft.TableSessionId],
                Status = "Paid"
            });
        }

        var cancelledBillIds = new HashSet<Guid>();
        foreach (var entry in ChangeTracker.Entries<BillCheckout>().Where(value => value.State == EntityState.Modified
            && value.Entity.JointBillId == null && value.Entity.BillId.HasValue
            && value.Property(nameof(BillCheckout.Status)).IsModified
            && value.Entity.Status is "ReleasePending" or "Released").ToArray())
        {
            var checkout = entry.Entity;
            var bill = Bills.Local.FirstOrDefault(value => value.BillId == checkout.BillId)
                ?? await Bills.AsNoTracking().SingleOrDefaultAsync(value => value.BillId == checkout.BillId, ct);
            if (bill?.Status != "Cancelled")
            {
                continue;
            }

            cancelledBillIds.Add(bill.BillId);
            CashierRealtimeOutbox.Enqueue(this, new CashierStateEvent
            {
                RestaurantId = bill.RestaurantId,
                Scope = "billing",
                Action = checkout.Status == "Released" ? "bill_cancelled" : "bill_cancelling",
                BillId = bill.BillId,
                TableSessionId = checkout.TableSessionRef,
                TableSessionIds = [checkout.TableSessionRef],
                Status = checkout.Status == "Released" ? "Cancelled" : "Cancelling"
            });
        }

        var changes = new Dictionary<Guid, (JointBill Group, string Action)>();
        foreach (var entry in ChangeTracker.Entries<JointBill>()
            .Where(value => value.State is EntityState.Added or EntityState.Modified).ToArray())
        {
            var group = entry.Entity;
            string? action = null;
            if (entry.State == EntityState.Added)
            {
                action = "joint_bill_preparing";
            }
            else if (entry.Property(nameof(JointBill.Status)).IsModified)
            {
                action = group.Status switch
                {
                    "Active" => "joint_bill_created",
                    "Cancelling" => "joint_bill_cancelling",
                    "Cancelled" => "joint_bill_cancelled",
                    _ => null
                };
            }
            else if (entry.Property(nameof(JointBill.PrintedAt)).IsModified)
            {
                action = group.PrintedAt.HasValue ? "joint_bill_printed" : "joint_bill_recalled";
            }

            if (action is not null)
            {
                changes[group.JointBillId] = (group, action);
            }
        }

        foreach (var entry in ChangeTracker.Entries<Bill>()
            .Where(value => value.State is EntityState.Added or EntityState.Modified).ToArray())
        {
            var bill = entry.Entity;
            var group = bill.PrimarySessionRef.HasValue
                ? Set<JointBill>().Local.FirstOrDefault(value => value.BillId == bill.BillId)
                    ?? await Set<JointBill>().SingleOrDefaultAsync(value => value.BillId == bill.BillId, ct)
                : null;
            if (group is not null)
            {
                if (entry.Property(nameof(Bill.Status)).IsModified && bill.Status == "Paid")
                {
                    changes[group.JointBillId] = (group, "joint_bill_paid");
                }
                else if (entry.State == EntityState.Modified && new[]
                {
                    nameof(Bill.CustomerRef), nameof(Bill.DiscountAmount), nameof(Bill.TotalAmount)
                }.Any(name => entry.Property(name).IsModified))
                {
                    changes.TryAdd(group.JointBillId, (group, "joint_bill_updated"));
                }

                continue;
            }

            if (cancelledBillIds.Contains(bill.BillId))
            {
                continue;
            }

            string? singleAction = null;
            if (entry.State == EntityState.Modified && entry.Property(nameof(Bill.Status)).IsModified && bill.Status == "Paid")
            {
                singleAction = "bill_paid";
            }
            else if (entry.State == EntityState.Modified && new[]
            {
                nameof(Bill.CustomerRef), nameof(Bill.DiscountAmount), nameof(Bill.TotalAmount),
                nameof(Bill.SubTotal), nameof(Bill.VatAmount), nameof(Bill.ServiceAmount)
            }.Any(name => entry.Property(name).IsModified))
            {
                singleAction = "bill_updated";
            }

            if (singleAction is null)
            {
                continue;
            }

            var storedSessions = await BillCheckouts
                .Where(value => value.BillId == bill.BillId && value.JointBillId == null)
                .Select(value => value.TableSessionRef)
                .ToArrayAsync(ct);
            var localSessions = ChangeTracker.Entries<BillCheckout>()
                .Where(value => value.Entity.BillId == bill.BillId && value.Entity.JointBillId == null)
                .Select(value => value.Entity.TableSessionRef);
            var singleSessions = storedSessions
                .Concat(localSessions)
                .Concat(bill.PrimarySessionRef.HasValue ? [bill.PrimarySessionRef.Value] : [])
                .Where(id => id != Guid.Empty)
                .Distinct()
                .OrderBy(id => id)
                .ToArray();
            if (singleSessions.Length == 0 || bill.RestaurantId == Guid.Empty)
            {
                continue;
            }

            CashierRealtimeOutbox.Enqueue(this, new CashierStateEvent
            {
                RestaurantId = bill.RestaurantId,
                Scope = "billing",
                Action = singleAction,
                BillId = bill.BillId,
                TableSessionId = singleSessions[0],
                TableSessionIds = singleSessions,
                Status = bill.Status
            });
        }

        foreach (var (group, action) in changes.Values)
        {
            var stored = await BillCheckouts.Where(value => value.JointBillId == group.JointBillId)
                .Select(value => value.TableSessionRef).ToArrayAsync(ct);
            var sessions = stored.Concat(ChangeTracker.Entries<BillCheckout>()
                    .Where(value => value.Entity.JointBillId == group.JointBillId)
                    .Select(value => value.Entity.TableSessionRef)).Distinct()
                .OrderBy(id => id == group.PrimarySessionRef ? 0 : 1).ThenBy(id => id).ToArray();
            var bill = group.BillId.HasValue
                ? Bills.Local.FirstOrDefault(value => value.BillId == group.BillId)
                    ?? await Bills.AsNoTracking().SingleOrDefaultAsync(value => value.BillId == group.BillId, ct)
                : null;
            var status = bill?.Status == "Paid" ? "Paid" : group.Status == "Active"
                ? (group.PrintedAt.HasValue ? "Printed" : "Prepared") : group.Status;
            CashierRealtimeOutbox.Enqueue(this, new CashierStateEvent
            {
                RestaurantId = group.RestaurantId,
                Scope = "joint-bills",
                Action = action,
                JointBillId = group.JointBillId,
                BillId = group.BillId,
                TableSessionId = group.PrimarySessionRef,
                TableSessionIds = sessions,
                Status = status
            });
        }
    }
}

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shared.Common.Realtime;

namespace Shared.Persistence.Notifications;

// Reuses the existing transactional outbox. These invalidations are dispatched
// directly to SignalR; they do not create inbox notifications for staff.
public static class CashierRealtimeOutbox
{
    public const string Prefix = "CashierRealtime:";

    public static void Enqueue(DbContext db, CashierStateEvent value)
    {
        if (value.RestaurantId == Guid.Empty || value.TableSessionIds.Count == 0)
        {
            return;
        }

        foreach (var entry in db.ChangeTracker.Entries<NotificationOutbox>()
            .Where(entry => entry.State == EntityState.Added && entry.Entity.EventKey.StartsWith(Prefix)).ToArray())
        {
            var pending = JsonSerializer.Deserialize<CashierStateEvent>(entry.Entity.Payload);
            if (pending?.Scope == value.Scope && pending.RestaurantId == value.RestaurantId && pending.JointBillId == value.JointBillId
                && pending.OrderId == value.OrderId && pending.BillId == value.BillId
                && pending.TableSessionId == value.TableSessionId)
            {
                value.EventId = pending.EventId;
                value.OccurredAt = pending.OccurredAt;
                entry.Entity.Payload = JsonSerializer.Serialize(value);
                return;
            }
        }

        db.Set<NotificationOutbox>().Add(new NotificationOutbox
        {
            NotificationOutboxId = value.EventId,
            RestaurantId = value.RestaurantId,
            EventKey = Prefix + value.EventId.ToString("N"),
            Payload = JsonSerializer.Serialize(value),
            CreatedAt = value.OccurredAt.UtcDateTime,
            NextAttemptAt = value.OccurredAt.UtcDateTime
        });
    }
}

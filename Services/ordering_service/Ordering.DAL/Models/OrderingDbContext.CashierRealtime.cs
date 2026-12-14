using Microsoft.EntityFrameworkCore;
using Shared.Common.Realtime;
using Shared.Persistence.Notifications;

namespace Ordering.DAL.Models;

public partial class OrderingDbContext
{
    private async Task CaptureCashierRealtime(CancellationToken ct)
    {
        var ids = ChangeTracker.Entries<Order>().Where(value => value.State is EntityState.Added or EntityState.Modified)
            .Select(value => value.Entity.OrderId).ToHashSet();
        var itemChanges = ChangeTracker.Entries<OrderItem>()
            .Where(value => value.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray();
        foreach (var item in itemChanges)
        {
            ids.Add(item.Entity.OrderId);
        }

        foreach (var option in ChangeTracker.Entries<OrderItemOption>()
            .Where(value => value.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray())
        {
            var item = option.Entity.OrderItem ?? await OrderItems.FindAsync([option.Entity.OrderItemId], ct);
            if (item is not null)
            {
                ids.Add(item.OrderId);
            }
        }

        foreach (var id in ids)
        {
            var order = ChangeTracker.Entries<Order>().FirstOrDefault(value => value.Entity.OrderId == id)?.Entity
                ?? await Orders.FindAsync([id], ct);
            if (order is null || order.Channel == "Takeaway" || !order.TableSessionRef.HasValue)
            {
                continue;
            }

            var entry = Entry(order);
            var cancelled = itemChanges.Any(value => value.Entity.OrderId == id
                && (value.Entity.Status == "Cancelled" || value.Property(nameof(OrderItem.CancelledQuantity)).IsModified));
            var action = entry.State == EntityState.Added ? "order_created"
                : cancelled ? "item_cancelled"
                : Changed(entry, nameof(Order.Status)) && order.Status == "Confirmed" ? "order_confirmed"
                : Changed(entry, nameof(Order.Status)) && order.Status == "Cancelled" ? "order_cancelled"
                : "order_items_updated";
            CashierRealtimeOutbox.Enqueue(this, new CashierStateEvent
            {
                RestaurantId = order.RestaurantRef ?? CurrentRestaurantId ?? Guid.Empty,
                Scope = "orders",
                Action = action,
                OrderId = order.OrderId,
                TableSessionId = order.TableSessionRef,
                TableSessionIds = [order.TableSessionRef.Value],
                Status = order.Status
            });
        }
    }
}

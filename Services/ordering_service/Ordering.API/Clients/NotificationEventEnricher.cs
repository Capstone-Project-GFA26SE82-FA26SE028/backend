using Microsoft.EntityFrameworkCore;
using Ordering.DAL.Models;
using RestaurantIsolation;
using Shared.Common.Notifications;

namespace Ordering.API.Clients;

public sealed class NotificationEventEnricher(OrderingDbContext db) : INotificationEventEnricher
{
    public async Task Enrich(NotificationEvent value, CancellationToken ct)
    {
        if (value.Type != "KitchenOrderAccepted")
        {
            return;
        }

        var userIds = await db.KitchenAssignments
            .Where(assignment => assignment.KitchenStationId == value.KitchenStationId && assignment.KitchenStation.IsActive)
            .Select(assignment => assignment.UserRef)
            .Distinct()
            .ToArrayAsync(ct);
        if (userIds.Length == 0)
        {
            throw new InvalidOperationException("Chưa có nhân viên phụ trách trạm bếp; thông báo sẽ được thử lại.");
        }

        value.KitchenUserIds = userIds;
        value.KitchenUserId = userIds[0];
    }
}

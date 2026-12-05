namespace Identity.BLL.Interfaces;

public sealed record NotificationRealtimeDispatch(
    Guid NotificationId,
    Guid RestaurantId,
    string Type,
    string Title,
    string Message,
    string EntityType,
    Guid EntityId,
    DateTime CreatedAt,
    IReadOnlyCollection<Guid> RecipientUserIds);

public interface INotificationRealtimeDispatcher
{
    Task DispatchAsync(NotificationRealtimeDispatch notification, CancellationToken ct);
}

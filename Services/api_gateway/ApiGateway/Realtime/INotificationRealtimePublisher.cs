namespace ApiGateway.Realtime;

public interface INotificationRealtimePublisher
{
    Task DispatchAsync(NotificationDispatchRequest payload, CancellationToken ct);
}

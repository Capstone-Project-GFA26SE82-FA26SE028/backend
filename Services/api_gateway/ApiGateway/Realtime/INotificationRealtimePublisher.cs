namespace ApiGateway.Realtime;

public interface INotificationRealtimePublisher
{
    Task DispatchAsync(NotificationDispatchRequest payload, CancellationToken ct);

    Task PublishUserEventAsync(Guid userId, string eventName, object payload, CancellationToken ct)
    {
        return Task.CompletedTask;
    }
}

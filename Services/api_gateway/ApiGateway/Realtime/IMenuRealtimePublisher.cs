namespace ApiGateway.Realtime;

public interface IMenuRealtimePublisher
{
    Task PublishMenuUpdatedAsync(MenuRealtimeEvent payload, CancellationToken ct);
}

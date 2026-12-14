namespace ApiGateway.Realtime;

public interface ICartRealtimePublisher
{
    Task PublishCartUpdatedAsync(CartRealtimeEvent payload, CancellationToken ct);
}

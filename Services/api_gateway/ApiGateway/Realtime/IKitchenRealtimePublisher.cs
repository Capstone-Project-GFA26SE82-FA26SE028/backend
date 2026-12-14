namespace ApiGateway.Realtime;

public interface IKitchenRealtimePublisher
{
    Task PublishKitchenUpdatedAsync(KitchenRealtimeEvent payload, CancellationToken ct);
}

namespace ApiGateway.Realtime;

public interface IPlatformRealtimePublisher
{
    Task PublishPlatformUpdatedAsync(PlatformRealtimeEvent payload, CancellationToken ct);
}

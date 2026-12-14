namespace ApiGateway.Realtime;

public interface ITakeawayRealtimePublisher
{
    Task PublishOrderUpdatedAsync(TakeawayOrderRealtimeEvent payload, CancellationToken ct);
}

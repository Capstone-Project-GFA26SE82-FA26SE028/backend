namespace ApiGateway.Realtime;

public interface IMenuRealtimePublisher
{
    Task PublishMenuUpdatedAsync(MenuRealtimeEvent payload, CancellationToken ct);

    Task PublishRestaurantsChangedAsync(Guid? restaurantId, string action, CancellationToken ct)
    {
        return Task.CompletedTask;
    }
}

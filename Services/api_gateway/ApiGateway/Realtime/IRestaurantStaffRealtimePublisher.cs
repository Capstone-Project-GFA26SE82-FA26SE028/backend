namespace ApiGateway.Realtime;

public interface IRestaurantStaffRealtimePublisher
{
    Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct);
    Task PublishCashierUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    Task PublishCashierCommittedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
    {
        return PublishCashierUpdatedAsync(payload, ct);
    }

    Task PublishInventoryUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
}

namespace ApiGateway.Realtime;

public interface IRestaurantStaffRealtimePublisher
{
    Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct);
    Task PublishCashierUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    Task PublishInventoryUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
}

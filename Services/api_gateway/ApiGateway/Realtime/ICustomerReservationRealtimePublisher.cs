namespace ApiGateway.Realtime;

public interface ICustomerReservationRealtimePublisher
{
    Task PublishReservationUpdatedAsync(CustomerReservationRealtimeEvent payload, CancellationToken ct);
}

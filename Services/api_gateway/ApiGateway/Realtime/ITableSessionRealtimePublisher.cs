namespace ApiGateway.Realtime;

public interface ITableSessionRealtimePublisher
{
    Task PublishOrdersUpdatedAsync(TableSessionOrdersRealtimeEvent payload, CancellationToken ct);

    Task PublishStaffCallUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct);

    Task PublishPaymentRequestUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct);

    Task PublishBillingUpdatedAsync(TableSessionBillingRealtimeEvent payload, CancellationToken ct);
}

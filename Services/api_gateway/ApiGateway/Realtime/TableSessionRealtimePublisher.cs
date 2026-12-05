using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class TableSessionRealtimePublisher(
    IHubContext<TableSessionHub> hubContext,
    ILogger<TableSessionRealtimePublisher> logger) : ITableSessionRealtimePublisher
{
    public Task PublishOrdersUpdatedAsync(TableSessionOrdersRealtimeEvent payload, CancellationToken ct)
    {
        return PublishAsync(payload.TableSessionId, "OrdersUpdated", payload, ct);
    }

    public Task PublishStaffCallUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct)
    {
        return PublishAsync(payload.TableSessionId, "StaffCallUpdated", payload, ct);
    }

    public Task PublishPaymentRequestUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct)
    {
        return PublishAsync(payload.TableSessionId, "PaymentRequestUpdated", payload, ct);
    }

    public Task PublishBillingUpdatedAsync(TableSessionBillingRealtimeEvent payload, CancellationToken ct)
    {
        return PublishAsync(payload.TableSessionId, "BillingUpdated", payload, ct);
    }

    private async Task PublishAsync<TPayload>(
        Guid sessionId,
        string eventName,
        TPayload payload,
        CancellationToken ct)
    {
        if (sessionId == Guid.Empty)
        {
            return;
        }

        try
        {
            await hubContext.Clients
                .Group(TableSessionHub.GroupName(sessionId))
                .SendAsync(eventName, payload, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to publish {EventName} for table session {TableSessionId}.",
                eventName,
                sessionId);
        }
    }
}

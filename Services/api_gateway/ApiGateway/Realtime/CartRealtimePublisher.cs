using Microsoft.AspNetCore.SignalR;

namespace ApiGateway.Realtime;

public sealed class CartRealtimePublisher(
    IHubContext<TableSessionHub> hubContext,
    ILogger<CartRealtimePublisher> logger) : ICartRealtimePublisher
{
    public async Task PublishCartUpdatedAsync(CartRealtimeEvent payload, CancellationToken ct)
    {
        try
        {
            await hubContext.Clients
                .Group(TableSessionHub.GroupName(payload.TableSessionId))
                .SendAsync("CartUpdated", payload, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Failed to publish realtime cart update for session {TableSessionId}.",
                payload.TableSessionId);
        }
    }
}

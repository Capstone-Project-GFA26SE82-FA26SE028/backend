using AI.API.Diagnostics;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Settings;
using Backend.Contracts.Ordering;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace AI.API.Clients;

public sealed class OrderingPopularMenuClient(
    OrderGrpc.OrderGrpcClient client,
    IOptions<AISettings> settings,
    ILogger<OrderingPopularMenuClient> logger) : IPopularMenuClient
{
    public async Task<IReadOnlyList<PopularMenuItemDTO>> GetPopularItemsAsync(
        GuestContext guest,
        Guid restaurantId,
        int limit,
        int days,
        CancellationToken ct)
    {
        using var timing = new AssistantTiming(logger, "PopularItemsRead");
        try
        {
            var reply = await client.GetPopularItemsAsync(
                new PopularItemsRequest
                {
                    Access = new OrderingAccess
                    {
                        TableSessionId = guest.TableSessionId.ToString(),
                        GuestToken = guest.Token
                    },
                    Limit = limit,
                    Days = days
                },
                headers: new Metadata
                {
                    { "x-restaurant-id", restaurantId.ToString() }
                },
                deadline: DateTime.UtcNow.AddSeconds(settings.Value.DependencyTimeoutSeconds),
                cancellationToken: ct);

            var results = new List<PopularMenuItemDTO>();
            foreach (var item in reply.Items)
            {
                if (Guid.TryParse(item.ItemId, out var itemId) && itemId != Guid.Empty && item.TotalQuantity > 0)
                {
                    results.Add(new PopularMenuItemDTO(itemId, item.TotalQuantity, item.OrderCount));
                }
            }

            return results;
        }
        catch (RpcException ex)
        {
            logger.LogWarning("PopularItemsRead skipped due to gRPC error: {StatusCode}", ex.StatusCode);
            return [];
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("PopularItemsRead skipped due to timeout.");
            return [];
        }
    }
}

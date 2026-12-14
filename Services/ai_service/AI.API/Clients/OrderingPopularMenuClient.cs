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
    IHttpContextAccessor http,
    IOptions<AISettings> settings,
    ILogger<OrderingPopularMenuClient> logger) : IPopularMenuClient
{
    public async Task<PopularMenuContextDTO> GetMenuInsightsAsync(
        GuestContext guest,
        VerifiedGuest verifiedGuest,
        int limit,
        int days,
        CancellationToken ct)
    {
        using var timing = new AssistantTiming(logger, "PopularItemsRead");
        try
        {
            var request = new PopularItemsRequest
            {
                Limit = limit,
                Days = days
            };
            if (!guest.IsTakeaway)
            {
                request.Access = new OrderingAccess
                {
                    TableSessionId = guest.TableSessionId.ToString(),
                    GuestToken = guest.Token
                };
                if (verifiedGuest.CustomerId.HasValue)
                {
                    request.CustomerRef = verifiedGuest.CustomerId.Value.ToString();
                }
            }

            var headers = new Metadata
            {
                { "x-restaurant-id", verifiedGuest.RestaurantId.ToString() }
            };
            var authorization = http.HttpContext?.Request.Headers.Authorization.ToString();
            var hasAuthorization = !string.IsNullOrWhiteSpace(authorization);
            if (hasAuthorization)
            {
                headers.Add("authorization", authorization!);
            }

            var deadline = DateTime.UtcNow.AddSeconds(settings.Value.DependencyTimeoutSeconds);
            PopularItemsReply reply;
            try
            {
                reply = await client.GetPopularItemsAsync(
                    request,
                    headers: headers,
                    deadline: deadline,
                    cancellationToken: ct);
            }
            catch (RpcException ex) when (guest.IsTakeaway && hasAuthorization
                && ex.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied)
            {
                var publicHeaders = new Metadata
                {
                    { "x-restaurant-id", verifiedGuest.RestaurantId.ToString() }
                };
                reply = await client.GetPopularItemsAsync(
                    request,
                    headers: publicHeaders,
                    deadline: deadline,
                    cancellationToken: ct);
            }

            var popular = MapItems(reply.Items);
            var favorites = MapItems(reply.CustomerFavorites);
            var customerName = reply.HasCustomerName && !string.IsNullOrWhiteSpace(reply.CustomerName)
                ? reply.CustomerName.Trim()
                : verifiedGuest.CustomerName;
            var isAuthenticated = reply.IsCustomerAuthenticated || verifiedGuest.CustomerId.HasValue;

            return new PopularMenuContextDTO(popular, favorites, isAuthenticated, customerName);
        }
        catch (RpcException ex)
        {
            logger.LogWarning("PopularItemsRead skipped due to gRPC error: {StatusCode}", ex.StatusCode);
            return new PopularMenuContextDTO([], [], verifiedGuest.CustomerId.HasValue, verifiedGuest.CustomerName);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("PopularItemsRead skipped due to timeout.");
            return new PopularMenuContextDTO([], [], verifiedGuest.CustomerId.HasValue, verifiedGuest.CustomerName);
        }
    }

    private static List<PopularMenuItemDTO> MapItems(Google.Protobuf.Collections.RepeatedField<PopularItemInfo> source)
    {
        var results = new List<PopularMenuItemDTO>();
        foreach (var item in source)
        {
            if (Guid.TryParse(item.ItemId, out var itemId) && itemId != Guid.Empty && item.TotalQuantity > 0)
            {
                results.Add(new PopularMenuItemDTO(itemId, item.TotalQuantity, item.OrderCount));
            }
        }

        return results;
    }
}

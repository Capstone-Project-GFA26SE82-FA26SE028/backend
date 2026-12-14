using System.Globalization;
using AI.API.Diagnostics;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Exceptions;
using AI.Common.Settings;
using Backend.Contracts.Ordering;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace AI.API.Clients;

public sealed class OrderingCartClient(
    CartGrpc.CartGrpcClient client,
    IOptions<AISettings> settings,
    ILogger<OrderingCartClient> logger,
    IHttpContextAccessor? http = null) : ICartClient
{
    public async Task<CartContextDTO> GetByIdAsync(GuestContext guest, Guid restaurantId, Guid cartId, CancellationToken ct)
    {
        using var timing = new AssistantTiming(logger, "CartRead");
        var headers = new Metadata
        {
            { "x-restaurant-id", restaurantId.ToString() }
        };
        var authorization = http?.HttpContext?.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(authorization))
        {
            headers.Add("authorization", authorization);
        }

        CartInfo reply;
        if (guest.IsTakeaway)
        {
            reply = await client.TakeawayAsync(new TakeawayCartRequest
            {
                RestaurantId = restaurantId.ToString(),
                CartId = cartId.ToString(),
                Operation = "Get",
                Version = string.Empty
            }, headers: headers, deadline: DateTime.UtcNow.AddSeconds(settings.Value.DependencyTimeoutSeconds), cancellationToken: ct);
        }
        else
        {
            reply = await client.GetByIdAsync(new CartIdRequest
            {
                Access = new OrderingAccess
                {
                    TableSessionId = guest.TableSessionId.ToString(),
                    GuestToken = guest.Token
                },
                CartId = cartId.ToString()
            }, headers: headers, deadline: DateTime.UtcNow.AddSeconds(settings.Value.DependencyTimeoutSeconds), cancellationToken: ct);
        }

        var sessionId = Guid.Empty;
        if (!guest.IsTakeaway)
        {
            if (!Guid.TryParse(reply.TableSessionId, out sessionId) || sessionId != guest.TableSessionId)
            {
                throw new AIException(503, "The cart response does not match the requested restaurant, session and cart.");
            }
        }

        if (!Guid.TryParse(reply.CartId, out var returnedCartId) || returnedCartId != cartId
            || !Guid.TryParse(reply.RestaurantId, out var cartRestaurantId) || cartRestaurantId != restaurantId
            || !DateTimeOffset.TryParse(reply.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiresAt)
            || string.IsNullOrEmpty(reply.Version))
        {
            throw new AIException(503, "The cart response does not match the requested restaurant, session and cart.");
        }

        var lines = new List<CartLineDTO>();
        foreach (var item in reply.Items)
        {
            if (!Guid.TryParse(item.ItemId, out var itemId) || itemId == Guid.Empty || item.Quantity <= 0)
            {
                throw new AIException(503, "The cart contains invalid item information.");
            }

            lines.Add(new CartLineDTO(itemId, item.Quantity));
        }

        return new CartContextDTO(returnedCartId, sessionId, cartRestaurantId, expiresAt, reply.Version, lines);
    }
}

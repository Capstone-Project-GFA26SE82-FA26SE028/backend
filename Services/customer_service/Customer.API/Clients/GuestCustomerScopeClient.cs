using Backend.Contracts.Restaurant;
using Customer.BLL.Interfaces;
using Grpc.Core;

namespace Customer.API.Clients;

public sealed class GuestCustomerScopeClient(GuestAccessGrpc.GuestAccessGrpcClient client) : IGuestCustomerScopeClient
{
    public async Task<Guid> Resolve(Guid sessionId, string phone, CancellationToken ct)
    {
        var reply = await client.ResolveJoinScopeAsync(new GuestJoinRequest
        {
            TableSessionId = sessionId.ToString(),
            PhoneOrCode = phone
        }, deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: ct);
        if (!Guid.TryParse(reply.RestaurantId, out var restaurantId) || restaurantId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Không xác minh được nhà hàng của phiên bàn."));
        }

        return restaurantId;
    }
}

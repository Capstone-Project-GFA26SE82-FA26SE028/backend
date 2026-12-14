using Backend.Contracts.Identity;

namespace ApiGateway.Realtime;

public sealed class RestaurantStaffScopeResolver(
    UserGrpc.UserGrpcClient usersClient,
    ILogger<RestaurantStaffScopeResolver> logger) : IRestaurantStaffScopeResolver
{
    public async Task<Guid?> ResolveRestaurantIdAsync(HttpContext? httpContext, CancellationToken ct)
    {
        if (httpContext is null)
        {
            return null;
        }

        var header = httpContext.Request.Headers["x-restaurant-id"].ToString();
        if (Guid.TryParse(header, out var headerId) && headerId != Guid.Empty)
        {
            return headerId;
        }

        var user = await RealtimeAuthHelper.GetActiveUserAsync(usersClient, httpContext, logger, ct);
        if (user is not null && Guid.TryParse(user.RestaurantId, out var userRestaurantId) && userRestaurantId != Guid.Empty)
        {
            return userRestaurantId;
        }

        return null;
    }
}

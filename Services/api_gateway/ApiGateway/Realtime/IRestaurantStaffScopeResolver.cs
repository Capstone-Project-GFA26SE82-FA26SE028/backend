namespace ApiGateway.Realtime;

public interface IRestaurantStaffScopeResolver
{
    Task<Guid?> ResolveRestaurantIdAsync(HttpContext? httpContext, CancellationToken ct);
}

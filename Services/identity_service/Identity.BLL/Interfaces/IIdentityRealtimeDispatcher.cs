namespace Identity.BLL.Interfaces;

public sealed record IdentityRealtimeDispatch(
    string Scope,
    string Action,
    Guid? UserId = null,
    Guid? RestaurantId = null,
    Guid? SourceRestaurantId = null,
    Guid? TargetRestaurantId = null);

public interface IIdentityRealtimeDispatcher
{
    Task DispatchAsync(IdentityRealtimeDispatch payload, CancellationToken ct);
}

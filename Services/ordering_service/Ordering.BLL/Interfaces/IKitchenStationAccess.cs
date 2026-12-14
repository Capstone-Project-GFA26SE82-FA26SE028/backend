namespace Ordering.BLL.Interfaces;

public sealed record KitchenAccessActor(Guid UserId, string RoleId);

public interface IKitchenStationAccess
{
    Task<IReadOnlyList<Guid>> GetOnlineRestaurantIdsAsync(CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<Guid>>([]);
    }

    Task RequireAsync(bool write, CancellationToken ct);

    Task<Guid> RequireKitchenTaskAccessAsync(CancellationToken ct);

    async Task<KitchenAccessActor> RequireStationAccessAsync(bool write, CancellationToken ct)
    {
        await RequireAsync(write, ct);
        return new KitchenAccessActor(Guid.Empty, string.Empty);
    }

    async Task<KitchenAccessActor> RequireKitchenTaskActorAsync(CancellationToken ct)
    {
        var userId = await RequireKitchenTaskAccessAsync(ct);
        return new KitchenAccessActor(userId, string.Empty);
    }
}

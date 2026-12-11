namespace Ordering.BLL.Interfaces;

public sealed record TakeawayActor(Guid UserId, bool IsCustomer, string RoleId);

public interface ITakeawayAccess
{
    Task<Guid> RequireCustomerAsync(CancellationToken ct);

    Task<TakeawayActor> GetActorAsync(Guid restaurantId, CancellationToken ct);

    Task<(Guid UserId, string? FullName)?> TryGetLoggedInCustomerAsync(CancellationToken ct)
    {
        return Task.FromResult<(Guid UserId, string? FullName)?>(null);
    }
}

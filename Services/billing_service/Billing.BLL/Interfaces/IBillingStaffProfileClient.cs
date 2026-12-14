namespace Billing.BLL.Interfaces;

public interface IBillingStaffProfileClient
{
    Task<IReadOnlyDictionary<Guid, string>> GetDisplayNamesAsync(
        Guid restaurantId,
        IReadOnlyCollection<Guid> userIds,
        CancellationToken ct);
}

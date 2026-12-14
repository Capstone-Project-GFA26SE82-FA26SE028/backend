namespace Inventory.BLL.Interfaces;

public interface IInventoryStaffProfileClient
{
    Task<string?> GetFullNameAsync(Guid restaurantId, Guid userId, CancellationToken ct);

    Task<IReadOnlyDictionary<Guid, string>> GetDisplayNamesAsync(Guid restaurantId, IReadOnlyCollection<Guid> userIds,
        CancellationToken ct);
}

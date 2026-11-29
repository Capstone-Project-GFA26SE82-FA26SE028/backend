using Ordering.DAL.Models;

namespace Ordering.BLL.Interfaces;

public interface ICookingInventoryClient
{
    Task<IReadOnlyDictionary<Guid, decimal>> DeductCookingIngredientsAsync(
        Guid cookingEventId,
        IReadOnlyList<KitchenTask> tasks,
        CancellationToken ct);
}

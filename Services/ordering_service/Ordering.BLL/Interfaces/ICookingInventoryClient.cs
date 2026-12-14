using Ordering.DAL.Models;

namespace Ordering.BLL.Interfaces;

public sealed record ReturnRestockTask(
    Guid TaskId,
    Guid OrderItemId,
    string DishName,
    int OriginalTaskQuantity,
    int ReturnQuantity);

public interface ICookingInventoryClient
{
    Task<IReadOnlyDictionary<Guid, decimal>> DeductCookingIngredientsAsync(
        Guid cookingEventId,
        IReadOnlyList<KitchenTask> tasks,
        CancellationToken ct);

    Task<bool> RestockForReturnAsync(
        Guid returnEventId,
        IReadOnlyList<ReturnRestockTask> items,
        CancellationToken ct)
    {
        return Task.FromResult(false);
    }

    Task<bool> ReverseReturnAsync(Guid returnEventId, CancellationToken ct)
    {
        return Task.FromResult(false);
    }
}

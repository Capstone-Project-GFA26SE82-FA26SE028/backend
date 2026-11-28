using Inventory.BLL.Interfaces;
using Inventory.Common;
using Inventory.Common.DTOs;
using Inventory.DAL.Models;
using Inventory.DAL.Repositories;
using Shared.Persistence.RestaurantIsolation;

namespace Inventory.BLL.Services;

public sealed class StockMovementService(StockMovementRepository repository, IngredientRepository ingredients,
    IInventoryAccess access, IInventoryStaffProfileClient staffProfiles, RestaurantDataScope scope)
{
    public async Task<PageDTO<StockMovement>> GetAll(Guid ingredientId, int page, int pageSize, CancellationToken ct)
    {
        await access.RequireAsync("Read", ct);
        InventoryValidation.Id(ingredientId);
        InventoryValidation.Page(page, pageSize);
        if (await ingredients.GetByIdAsync(ingredientId, ct) is null)
        {
            throw new InventoryException(404, "Không tìm thấy nguyên liệu.");
        }
        return await repository.GetAllAsync(ingredientId, page, pageSize, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetPerformerNamesAsync(
        IReadOnlyCollection<StockMovement> movements, CancellationToken ct)
    {
        var userIds = movements.Select(movement => movement.PerformedByRef.GetValueOrDefault())
            .Where(userId => userId != Guid.Empty)
            .Distinct()
            .ToArray();
        if (scope.RestaurantId is not Guid restaurantId || userIds.Length == 0)
        {
            return new Dictionary<Guid, string>();
        }

        return await staffProfiles.GetDisplayNamesAsync(restaurantId, userIds, ct);
    }
}

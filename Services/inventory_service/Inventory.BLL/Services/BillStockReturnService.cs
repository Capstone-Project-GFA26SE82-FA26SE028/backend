using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inventory.BLL.Interfaces;
using Inventory.Common;
using Inventory.DAL;
using Inventory.DAL.Models;
using Inventory.DAL.Repositories;
using Shared.Common.Billing;
using Shared.Persistence.RestaurantIsolation;

namespace Inventory.BLL.Services;

public sealed class BillStockReturnService(BillStockReturnRepository repository, IngredientRepository ingredients,
    StockLotRepository lots, InventoryTransaction transaction, IInventoryAccess access,
    RestaurantDataScope scope, TimeProvider clock)
{
    public async Task<BillStockReturnResult> Commit(BillStockReturnCommand request, CancellationToken ct)
    {
        var actor = await Require(request, ct);
        var hash = Hash(request);
        return await transaction.ExecuteAsync(async () =>
        {
            if (await repository.GetByIdAsync(ReversalId(request.BillId), ct) is not null)
            {
                throw new InventoryException(409, "Ghi nhận trả món của hóa đơn đã được hủy.");
            }

            var existing = await repository.GetByIdAsync(request.BillId, ct);
            if (existing is not null)
            {
                if (existing.RequestHash != hash || existing.Reason != "BillItemReturn")
                {
                    throw new InventoryException(409, "Mã hóa đơn đã ghi nhận trả món với dữ liệu khác.");
                }

                return Result(existing);
            }

            var source = await repository.GetSourceAsync(request.Items.Select(value => value.OrderItemId).ToArray(), ct);
            var entry = Entry(request.BillId, actor, "BillItemReturn", hash);
            foreach (var line in request.Items.Where(value => value.RestoreStock))
            {
                var movements = source.Where(value => value.OrderItemRef == line.OrderItemId
                    && value.KitchenTaskRef.HasValue && line.ActiveCookingTaskIds.Contains(value.KitchenTaskRef.Value)).ToArray();
                // Missing historical allocations never prevent correcting the customer's bill.
                // Do not invent a warehouse receipt or historical cost from today's recipe.
                if (movements.Length == 0 || movements.Any(value => value.QuantityChange >= 0
                    || !value.GoodsReceiptItemId.HasValue || value.CookingCostSnapshot is null or < 0))
                {
                    continue;
                }

                foreach (var movement in movements.OrderBy(value => value.IngredientId).ThenBy(value => value.StockMovementId))
                {
                    var quantity = decimal.Round(-movement.QuantityChange * line.ReturnedQuantity / line.OrderedQuantity, 6,
                        MidpointRounding.ToZero);
                    if (quantity == 0)
                    {
                        continue;
                    }

                    var ingredient = await ingredients.GetByIdAsync(movement.IngredientId, ct)
                        ?? throw new InventoryException(409, "Nguyên liệu của ghi nhận trả món không còn tồn tại.");
                    ingredient.StockQuantity += quantity;
                    entry.Movements.Add(new StockMovement
                    {
                        StockMovementId = Guid.NewGuid(),
                        StockIssueId = entry.StockIssueId,
                        IngredientId = movement.IngredientId,
                        GoodsReceiptItemId = movement.GoodsReceiptItemId,
                        OrderItemRef = line.OrderItemId,
                        MovementType = "BillItemReturn",
                        QuantityChange = quantity,
                        CookingCostSnapshot = decimal.Round(movement.CookingCostSnapshot!.Value * quantity / -movement.QuantityChange,
                            8, MidpointRounding.ToZero),
                        PerformedByRef = actor,
                        Reason = "Trả món chưa dùng trên hóa đơn",
                        CreatedAt = clock.GetUtcNow().UtcDateTime
                    });
                }
            }

            repository.Add(entry);
            return Result(entry);
        }, ct);
    }

    public async Task<BillStockReturnResult> Reverse(BillStockReturnCommand request, CancellationToken ct)
    {
        var actor = await Require(request, ct);
        return await transaction.ExecuteAsync(async () =>
        {
            var reversalId = ReversalId(request.BillId);
            var reversed = await repository.GetByIdAsync(reversalId, ct);
            if (reversed is not null)
            {
                if (reversed.Reason != "ReverseBillItemReturn" || reversed.RequestHash != Hash(request))
                {
                    throw new InventoryException(409, "Mã hoàn tác trả món không khớp hóa đơn.");
                }

                return new BillStockReturnResult();
            }

            var original = await repository.GetByIdAsync(request.BillId, ct);
            if (original is not null && (original.Reason != "BillItemReturn" || original.RequestHash != Hash(request)))
            {
                throw new InventoryException(409, "Dữ liệu trả món không khớp hóa đơn cần hoàn tác.");
            }

            var reversal = Entry(reversalId, actor, "ReverseBillItemReturn", Hash(request));
            foreach (var allocation in (original?.Movements ?? []).GroupBy(value => new { value.IngredientId, value.GoodsReceiptItemId }))
            {
                var ingredient = await ingredients.GetByIdAsync(allocation.Key.IngredientId, ct)
                    ?? throw new InventoryException(409, "Không tìm thấy nguyên liệu cần hoàn tác.");
                var quantity = allocation.Sum(value => value.QuantityChange);
                var lot = (await lots.GetAllAsync(ingredient.IngredientId, ct))
                    .SingleOrDefault(value => value.GoodsReceiptItemId == allocation.Key.GoodsReceiptItemId);
                if (ingredient.StockQuantity < quantity || lot is null || lot.RemainingQuantity < quantity)
                {
                    throw new InventoryException(409, "Phần hàng nhập lại đã được sử dụng. Cần đối soát kho trước khi hoàn tất hủy hóa đơn.");
                }

                ingredient.StockQuantity -= quantity;
                foreach (var movement in allocation)
                {
                    reversal.Movements.Add(new StockMovement
                    {
                        StockMovementId = Guid.NewGuid(),
                        StockIssueId = reversalId,
                        IngredientId = movement.IngredientId,
                        GoodsReceiptItemId = movement.GoodsReceiptItemId,
                        OrderItemRef = movement.OrderItemRef,
                        MovementType = "ReverseBillItemReturn",
                        QuantityChange = -movement.QuantityChange,
                        CookingCostSnapshot = -movement.CookingCostSnapshot,
                        PerformedByRef = actor,
                        Reason = "Hoàn tác trả món do hủy lập hóa đơn",
                        CreatedAt = clock.GetUtcNow().UtcDateTime
                    });
                }
            }

            // A reversal with no original is a tombstone: a delayed Commit cannot add stock later.
            repository.Add(reversal);
            return new BillStockReturnResult();
        }, ct);
    }

    private async Task<Guid> Require(BillStockReturnCommand request, CancellationToken ct)
    {
        if (request is null || request.BillId == Guid.Empty || request.RestaurantId != scope.RestaurantId
            || request.Items is null || request.Items.Count is < 1 or > 500
            || request.Items.Any(value => value is null || value.OrderItemId == Guid.Empty || value.OrderedQuantity < 1
                || value.ReturnedQuantity < 1 || value.ReturnedQuantity > value.OrderedQuantity
                || value.ActiveCookingTaskIds is null || value.ActiveCookingTaskIds.Count > 1000
                || value.ActiveCookingTaskIds.Any(id => id == Guid.Empty)
                || value.ActiveCookingTaskIds.Distinct().Count() != value.ActiveCookingTaskIds.Count)
            || request.Items.Select(value => value.OrderItemId).Distinct().Count() != request.Items.Count)
        {
            throw new InventoryException(400, "Dữ liệu trả món hoặc phạm vi nhà hàng không hợp lệ.");
        }

        return await access.RequireAsync("BillReturn", ct);
    }

    private StockIssue Entry(Guid id, Guid actor, string reason, string hash)
    {
        return new StockIssue
        {
            StockIssueId = id,
            CreatedByRef = actor,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
            Reason = reason,
            RequestHash = hash
        };
    }

    private static Guid ReversalId(Guid billId)
    {
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("ReverseBillItemReturn:" + billId.ToString("N")))[..16]);
    }

    private static string Hash(BillStockReturnCommand request)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            request.BillId,
            request.RestaurantId,
            Items = request.Items.OrderBy(value => value.OrderItemId)
        }))));
    }

    private static BillStockReturnResult Result(StockIssue value)
    {
        return new BillStockReturnResult
        {
            RestoredCosts = value.Movements.GroupBy(move => move.OrderItemRef!.Value)
                .ToDictionary(group => group.Key, group => group.Sum(move => move.CookingCostSnapshot ?? 0))
        };
    }
}

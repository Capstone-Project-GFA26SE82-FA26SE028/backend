using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inventory.BLL.Interfaces;
using Inventory.Common;
using Inventory.Common.DTOs;
using Inventory.DAL;
using Inventory.DAL.Models;
using Inventory.DAL.Repositories;
using Shared.Persistence.RestaurantIsolation;

namespace Inventory.BLL.Services;

public sealed class StockIssueService(
    StockIssueRepository repository,
    StockLotRepository lots,
    IngredientRepository ingredients,
    InventoryTransaction transaction,
    IInventoryAccess access,
    TimeProvider clock,
    IInventoryStaffProfileClient? staffProfiles = null,
    RestaurantDataScope? scope = null)
{
    public async Task<StockIssue> Create(StockIssueWriteDTO request, CancellationToken ct)
    {
        var actor = await access.RequireAsync("Issue", ct);
        InventoryValidation.Id(request.StockIssueId);
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length is < 1 or > 1000 || reason.Any(char.IsControl)
            || request.Items is null || request.Items.Count is < 1 or > 100
            || request.Items.Any(x => x is null || x.IngredientId == Guid.Empty || x.Quantity <= 0 || !InventoryValidation.Quantity(x.Quantity))
            || request.Items.Any(x => x.GoodsReceiptItemId.HasValue && x.GoodsReceiptItemId.Value == Guid.Empty)
            || request.Items.Select(x => (x.IngredientId, x.GoodsReceiptItemId)).Distinct().Count() != request.Items.Count)
        {
            throw new InventoryException(400, "Cung cấp lý do xuất kho và 1-100 nguyên liệu/lô không trùng lặp với số lượng đơn vị cơ sở dương (tối đa 6 chữ số thập phân).");
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            Reason = reason,
            Items = request.Items.OrderBy(x => x.IngredientId).ThenBy(x => x.GoodsReceiptItemId).Select(x => new
            {
                x.IngredientId,
                GoodsReceiptItemId = x.GoodsReceiptItemId?.ToString(),
                IsDisposal = x.IsDisposal,
                Quantity = x.Quantity.ToString("0.######", CultureInfo.InvariantCulture)
            }).ToList()
        }))));
        return await transaction.ExecuteAsync(async () =>
        {
            var existing = await repository.GetByIdAsync(request.StockIssueId, ct);
            if (existing is not null)
            {
                if (existing.RequestHash != hash || existing.CreatedByRef != actor)
                {
                    throw new InventoryException(409, "Mã phiếu xuất đã được dùng với dữ liệu khác hoặc bởi tài khoản khác.");
                }
                return existing;
            }
            var issue = new StockIssue
            {
                StockIssueId = request.StockIssueId,
                CreatedByRef = actor,
                CreatedAt = clock.GetUtcNow().UtcDateTime,
                Reason = reason,
                RequestHash = hash
            };
            var today = StockLotService.BusinessDate(clock);
            foreach (var line in request.Items.OrderBy(x => x.IngredientId).ThenBy(x => x.GoodsReceiptItemId))
            {
                var ingredient = await ingredients.GetByIdAsync(line.IngredientId, ct)
                    ?? throw new InventoryException(404, "Không tìm thấy nguyên liệu.");
                if ((!line.IsDisposal && !ingredient.IsActive) || ingredient.StockQuantity < line.Quantity)
                {
                    throw new InventoryException(409, !ingredient.IsActive ? "Nguyên liệu đang ngừng hoạt động." : "Không đủ tồn kho.");
                }
                var available = await lots.GetAllAsync(line.IngredientId, ct);
                if (available.Any(x => x.RemainingQuantity < 0))
                {
                    throw new InventoryException(409, "Số dư lô hàng không nhất quán. Vui lòng đối soát kiểm kê trước khi xuất kho.");
                }

                if (line.GoodsReceiptItemId.HasValue && line.GoodsReceiptItemId.Value != Guid.Empty)
                {
                    var targetLot = available.FirstOrDefault(x => x.GoodsReceiptItemId == line.GoodsReceiptItemId.Value)
                        ?? throw new InventoryException(404, "Không tìm thấy lô hàng tương ứng của nguyên liệu.");

                    if (targetLot.RemainingQuantity < line.Quantity)
                    {
                        throw new InventoryException(409, $"Số lượng xuất ({line.Quantity:0.######}) vượt quá số dư khả dụng trong lô hàng ({targetLot.RemainingQuantity:0.######}).");
                    }

                    if (!line.IsDisposal && targetLot.ExpiryDate.HasValue && targetLot.ExpiryDate < today)
                    {
                        throw new InventoryException(409, "Không thể xuất dùng lô hàng đã hết hạn sử dụng. Vui lòng chọn hình thức xuất hủy để xử lý.");
                    }

                    var movementType = line.IsDisposal ? "Disposal" : "Issue";
                    issue.Movements.Add(new StockMovement
                    {
                        StockMovementId = Guid.NewGuid(),
                        StockIssueId = issue.StockIssueId,
                        IngredientId = line.IngredientId,
                        GoodsReceiptItemId = targetLot.GoodsReceiptItemId,
                        MovementType = movementType,
                        QuantityChange = -line.Quantity,
                        PerformedByRef = actor,
                        Reason = reason,
                        CreatedAt = issue.CreatedAt
                    });

                    targetLot.RemainingQuantity -= line.Quantity;
                    ingredient.StockQuantity -= line.Quantity;
                }
                else
                {
                    var remaining = line.Quantity;
                    foreach (var lot in available.Where(x => x.ExpiryDate >= today && x.RemainingQuantity > 0))
                    {
                        var quantity = Math.Min(remaining, lot.RemainingQuantity);
                        issue.Movements.Add(new StockMovement
                        {
                            StockMovementId = Guid.NewGuid(),
                            StockIssueId = issue.StockIssueId,
                            IngredientId = line.IngredientId,
                            GoodsReceiptItemId = lot.GoodsReceiptItemId,
                            MovementType = "Issue",
                            QuantityChange = -quantity,
                            PerformedByRef = actor,
                            Reason = reason,
                            CreatedAt = issue.CreatedAt
                        });
                        lot.RemainingQuantity -= quantity;
                        remaining -= quantity;
                        if (remaining == 0)
                        {
                            break;
                        }
                    }
                    if (remaining > 0)
                    {
                        throw new InventoryException(409, "Không đủ tồn kho trong các lô hàng còn hạn. Chưa thực hiện xuất kho.");
                    }
                    ingredient.StockQuantity -= line.Quantity;
                }
            }
            await repository.CreateAsync(issue, ct);
            return issue;
        }, ct);
    }

    public async Task<CookingDeductionResultDTO> DeductForCooking(CookingDeductionDTO request, CancellationToken ct)
    {
        var actor = await access.RequireAsync("Cooking", ct);
        InventoryValidation.Id(request.CookingEventId);

        if (request.Items is null || request.Items.Count == 0)
        {
            return new CookingDeductionResultDTO
            {
                StockIssueId = request.CookingEventId,
                Movements = [],
                LowStockAlerts = []
            };
        }

        var hasIngredients = request.Items.Any(i => i.Ingredients is not null && i.Ingredients.Count > 0);
        if (!hasIngredients)
        {
            return new CookingDeductionResultDTO
            {
                StockIssueId = request.CookingEventId,
                Movements = [],
                LowStockAlerts = []
            };
        }

        if (request.Items.Select(item => item.TaskId).Distinct().Count() != request.Items.Count)
        {
            throw new InventoryException(400, "Không được trùng mã nhiệm vụ bếp trong cùng yêu cầu.");
        }

        foreach (var item in request.Items)
        {
            InventoryValidation.Id(item.TaskId);
            InventoryValidation.Id(item.OrderItemId);
            if (item.Quantity <= 0)
            {
                throw new InventoryException(400, "Số lượng khẩu phần món ăn phải lớn hơn 0.");
            }

            if (item.Ingredients is not null)
            {
                foreach (var line in item.Ingredients)
                {
                    if (line.IngredientId == Guid.Empty || line.Quantity <= 0 || !InventoryValidation.Quantity(line.Quantity))
                    {
                        throw new InventoryException(400, "Cung cấp mã nguyên liệu hợp lệ và số lượng dương.");
                    }
                }
            }
        }

        return await transaction.ExecuteAsync(async () =>
        {
            var existing = await repository.GetByIdAsync(request.CookingEventId, ct);
            if (existing is not null)
            {
                return new CookingDeductionResultDTO
                {
                    StockIssueId = existing.StockIssueId,
                    Movements = existing.Movements.Select(MapMovement).ToList(),
                    TaskCosts = TaskCosts(existing.Movements),
                    LowStockAlerts = []
                };
            }

            var previouslyDeducted = await repository.GetCookingMovementsAsync(request.Items.Select(item => item.TaskId).ToArray(), ct);
            var requestedByTask = request.Items.ToDictionary(item => item.TaskId);
            foreach (var recorded in previouslyDeducted.GroupBy(move => move.KitchenTaskRef!.Value))
            {
                var requested = requestedByTask[recorded.Key];
                var quantities = requested.Ingredients.GroupBy(line => line.IngredientId)
                    .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));
                var allocations = recorded.GroupBy(move => move.IngredientId).ToArray();
                if (recorded.Any(move => move.OrderItemRef != requested.OrderItemId)
                    || allocations.Length != quantities.Count
                    || allocations.Any(group => quantities.GetValueOrDefault(group.Key) != -group.Sum(move => move.QuantityChange)))
                {
                    throw new InventoryException(409, "Nhiệm vụ bếp đã xuất kho với dữ liệu khác. Vui lòng đối soát trước khi chế biến lại.");
                }
            }

            var processedTasks = previouslyDeducted.Select(move => move.KitchenTaskRef).ToHashSet();
            var pending = request.Items.Where(item => !processedTasks.Contains(item.TaskId) && item.Ingredients is { Count: > 0 }).ToList();
            if (pending.Count == 0)
            {
                return new CookingDeductionResultDTO
                {
                    StockIssueId = previouslyDeducted[0].StockIssueId ?? request.CookingEventId,
                    Movements = previouslyDeducted.Select(MapMovement).ToList(),
                    TaskCosts = TaskCosts(previouslyDeducted)
                };
            }

            var totalNeededPerIngredient = new Dictionary<Guid, decimal>();
            foreach (var item in pending)
            {
                if (item.Ingredients is null)
                {
                    continue;
                }

                foreach (var line in item.Ingredients)
                {
                    if (totalNeededPerIngredient.TryGetValue(line.IngredientId, out var current))
                    {
                        totalNeededPerIngredient[line.IngredientId] = current + line.Quantity;
                    }
                    else
                    {
                        totalNeededPerIngredient[line.IngredientId] = line.Quantity;
                    }
                }
            }

            var today = StockLotService.BusinessDate(clock);
            var ingredientEntities = new Dictionary<Guid, Ingredient>();
            var availableLotsPerIngredient = new Dictionary<Guid, List<StockLotDTO>>();

            foreach (var (ingredientId, totalNeeded) in totalNeededPerIngredient)
            {
                var ingredient = await ingredients.GetByIdAsync(ingredientId, ct)
                    ?? throw new InventoryException(404, $"Không tìm thấy nguyên liệu '{ingredientId}'.");

                if (!ingredient.IsActive)
                {
                    throw new InventoryException(409, $"Nguyên liệu '{ingredient.IngredientName}' đang ngừng hoạt động.");
                }

                if (ingredient.StockQuantity < totalNeeded)
                {
                    throw new InventoryException(409, $"Nguyên liệu '{ingredient.IngredientName}' không đủ tồn kho (cần: {totalNeeded:0.######}, hiện có: {ingredient.StockQuantity:0.######}).");
                }

                var available = await lots.GetAllAsync(ingredientId, ct);
                if (available.Any(x => x.RemainingQuantity < 0))
                {
                    throw new InventoryException(409, "Số dư lô hàng không nhất quán. Vui lòng đối soát kiểm kê trước khi xuất kho.");
                }

                var unexpiredTotal = available
                    .Where(x => x.ExpiryDate >= today && x.RemainingQuantity > 0)
                    .Sum(x => x.RemainingQuantity);

                if (unexpiredTotal < totalNeeded)
                {
                    throw new InventoryException(409, $"Nguyên liệu '{ingredient.IngredientName}' không đủ tồn kho khả dụng chưa hết hạn (cần: {totalNeeded:0.######}, khả dụng: {unexpiredTotal:0.######}).");
                }

                ingredientEntities[ingredientId] = ingredient;
                availableLotsPerIngredient[ingredientId] = available
                    .Where(x => x.ExpiryDate >= today && x.RemainingQuantity > 0)
                    .Select(x => new StockLotDTO
                    {
                        GoodsReceiptItemId = x.GoodsReceiptItemId,
                        IngredientId = x.IngredientId,
                        ExpiryDate = x.ExpiryDate,
                        ReceivedAt = x.ReceivedAt,
                        ReceivedQuantity = x.ReceivedQuantity,
                        PurchaseAmount = x.PurchaseAmount,
                        RemainingQuantity = x.RemainingQuantity
                    }).ToList();
            }

            var reason = request.Items.Count == 1
                ? $"Chế biến món: {request.Items[0].DishName} (Vé: {request.Items[0].TaskId})"
                : $"Chế biến {request.Items.Count} món (Sự kiện: {request.CookingEventId})";

            var issue = new StockIssue
            {
                StockIssueId = request.CookingEventId,
                CreatedByRef = actor,
                CreatedAt = clock.GetUtcNow().UtcDateTime,
                Reason = reason,
                RequestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.CookingEventId.ToString())))
            };

            foreach (var item in pending)
            {
                if (item.Ingredients is null)
                {
                    continue;
                }

                var itemReason = string.IsNullOrWhiteSpace(item.DishName)
                    ? $"Chế biến món (Vé: {item.TaskId})"
                    : $"Chế biến món: {item.DishName} (Vé: {item.TaskId})";

                foreach (var line in item.Ingredients)
                {
                    var lotList = availableLotsPerIngredient[line.IngredientId];
                    var remaining = line.Quantity;

                    foreach (var lot in lotList.Where(x => x.RemainingQuantity > 0))
                    {
                        var quantity = Math.Min(remaining, lot.RemainingQuantity);
                        issue.Movements.Add(new StockMovement
                        {
                            StockMovementId = Guid.NewGuid(),
                            StockIssueId = issue.StockIssueId,
                            IngredientId = line.IngredientId,
                            GoodsReceiptItemId = lot.GoodsReceiptItemId,
                            MovementType = "Cooking",
                            QuantityChange = -quantity,
                            CookingEventRef = request.CookingEventId,
                            KitchenTaskRef = item.TaskId,
                            CookingCostSnapshot = AllocationCost(lot, quantity),
                            OrderItemRef = item.OrderItemId,
                            PerformedByRef = actor,
                            Reason = itemReason,
                            CreatedAt = issue.CreatedAt
                        });

                        lot.RemainingQuantity -= quantity;
                        remaining -= quantity;
                        if (remaining == 0)
                        {
                            break;
                        }
                    }
                }
            }

            var lowStockAlerts = new List<LowStockAlertDTO>();
            foreach (var (ingredientId, totalNeeded) in totalNeededPerIngredient)
            {
                var ingredient = ingredientEntities[ingredientId];
                ingredient.StockQuantity -= totalNeeded;

                if (ingredient.StockQuantity <= ingredient.LowStockThreshold)
                {
                    lowStockAlerts.Add(new LowStockAlertDTO
                    {
                        IngredientId = ingredient.IngredientId,
                        IngredientName = ingredient.IngredientName,
                        CurrentStock = ingredient.StockQuantity,
                        Threshold = ingredient.LowStockThreshold
                    });
                }
            }

            await repository.CreateAsync(issue, ct);

            return new CookingDeductionResultDTO
            {
                StockIssueId = issue.StockIssueId,
                Movements = previouslyDeducted.Concat(issue.Movements).Select(MapMovement).ToList(),
                TaskCosts = TaskCosts(previouslyDeducted.Concat(issue.Movements)),
                LowStockAlerts = lowStockAlerts
            };
        }, ct);
    }

    public async Task<ReturnRestockResultDTO> RestockForReturn(ReturnRestockDTO request, CancellationToken ct)
    {
        var actor = await access.RequireAsync("UnusedReturn", ct);
        InventoryValidation.Id(request.ReturnEventId);
        if (request.Items is null || request.Items.Count == 0)
        {
            return new ReturnRestockResultDTO();
        }

        if (request.Items.Select(item => item.TaskId).Distinct().Count() != request.Items.Count)
        {
            throw new InventoryException(400, "Không được trùng mã nhiệm vụ bếp trong yêu cầu trả món.");
        }

        foreach (var item in request.Items)
        {
            InventoryValidation.Id(item.TaskId);
            InventoryValidation.Id(item.OrderItemId);
            if (item.OriginalTaskQuantity <= 0 || item.ReturnQuantity <= 0 || item.ReturnQuantity > item.OriginalTaskQuantity)
            {
                throw new InventoryException(400, "Số lượng trả món nhập lại kho không hợp lệ.");
            }
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            request.Items.OrderBy(item => item.TaskId).Select(item => new
            {
                item.TaskId,
                item.OrderItemId,
                item.OriginalTaskQuantity,
                item.ReturnQuantity
            })))));

        return await transaction.ExecuteAsync(async () =>
        {
            var existing = await repository.GetByIdAsync(request.ReturnEventId, ct);
            if (existing is not null)
            {
                if (!string.Equals(existing.RequestHash, hash, StringComparison.Ordinal))
                {
                    throw new InventoryException(409, "Mã sự kiện trả món đã được dùng với dữ liệu khác.");
                }

                return new ReturnRestockResultDTO
                {
                    Restocked = true,
                    StockIssueId = existing.StockIssueId,
                    Movements = existing.Movements.Select(MapMovement).ToList()
                };
            }

            var taskIds = request.Items.Select(item => item.TaskId).ToArray();
            var taskMovements = await repository.GetTaskReturnEligibleMovementsAsync(taskIds, ct);
            var movementsByTask = taskMovements
                .Where(move => move.KitchenTaskRef.HasValue)
                .GroupBy(move => move.KitchenTaskRef!.Value)
                .ToDictionary(group => group.Key, group => group.ToList());

            var now = clock.GetUtcNow().UtcDateTime;
            var reason = request.Items.Count == 1
                ? $"Hoàn kho trả món chưa dùng: {request.Items[0].DishName} (Vé: {request.Items[0].TaskId})"
                : $"Hoàn kho trả món chưa dùng ({request.Items.Count} nhiệm vụ, sự kiện: {request.ReturnEventId})";

            var issue = new StockIssue
            {
                StockIssueId = request.ReturnEventId,
                CreatedByRef = actor,
                CreatedAt = now,
                Reason = reason,
                RequestHash = hash
            };

            var restockPerIngredient = new Dictionary<Guid, decimal>();

            foreach (var item in request.Items.OrderBy(x => x.TaskId))
            {
                if (!movementsByTask.TryGetValue(item.TaskId, out var moves))
                {
                    continue;
                }

                var cookingMoves = moves.Where(m => m.MovementType == "Cooking").ToList();
                if (cookingMoves.Count == 0)
                {
                    continue;
                }

                if (cookingMoves.Any(m => m.OrderItemRef.HasValue && m.OrderItemRef.Value != item.OrderItemId))
                {
                    throw new InventoryException(409, "Nhiệm vụ bếp không khớp với món trả lại.");
                }

                var itemReason = string.IsNullOrWhiteSpace(item.DishName)
                    ? $"Hoàn kho trả món chưa dùng (Vé: {item.TaskId})"
                    : $"Hoàn kho trả món chưa dùng: {item.DishName} (Vé: {item.TaskId})";

                foreach (var ingredientGroup in moves.GroupBy(m => m.IngredientId).OrderBy(g => g.Key))
                {
                    var lotGroups = ingredientGroup
                        .GroupBy(m => m.GoodsReceiptItemId)
                        .Select(lot =>
                        {
                            var lotMoves = lot.OrderBy(m => m.CreatedAt).ThenBy(m => m.StockMovementId).ToList();
                            var netDeducted = -lotMoves.Sum(m => m.QuantityChange);
                            var hasCost = lotMoves.All(m => m.CookingCostSnapshot.HasValue);
                            decimal? netCost = hasCost ? lotMoves.Sum(m => m.CookingCostSnapshot!.Value) : null;
                            var lastCooking = lotMoves.LastOrDefault(m => m.MovementType == "Cooking");
                            var receiptTime = lotMoves
                                .Select(m => m.GoodsReceiptItem?.GoodsReceipt?.ConfirmAt ?? m.GoodsReceiptItem?.GoodsReceipt?.CreatedAt)
                                .FirstOrDefault(t => t.HasValue);
                            return new
                            {
                                GoodsReceiptItemId = lot.Key,
                                NetDeducted = netDeducted,
                                NetCost = netCost,
                                CookingEventRef = lastCooking?.CookingEventRef,
                                SortTime = lastCooking?.CreatedAt ?? lotMoves[^1].CreatedAt,
                                ReceivedAt = receiptTime ?? DateTime.MinValue,
                                SortLotId = lot.Key ?? Guid.Empty
                            };
                        })
                        .Where(lot => lot.NetDeducted > 0)
                        .OrderByDescending(lot => lot.SortTime)
                        .ThenByDescending(lot => lot.ReceivedAt)
                        .ThenByDescending(lot => lot.SortLotId)
                        .ToList();

                    var totalNetDeducted = lotGroups.Sum(lot => lot.NetDeducted);
                    if (totalNetDeducted <= 0)
                    {
                        continue;
                    }

                    var targetRestock = item.ReturnQuantity == item.OriginalTaskQuantity
                        ? totalNetDeducted
                        : decimal.Round(
                            totalNetDeducted * item.ReturnQuantity / item.OriginalTaskQuantity,
                            6,
                            MidpointRounding.AwayFromZero);

                    if (targetRestock <= 0)
                    {
                        continue;
                    }

                    var remaining = Math.Min(targetRestock, totalNetDeducted);
                    foreach (var lot in lotGroups)
                    {
                        var quantity = Math.Min(remaining, lot.NetDeducted);
                        if (quantity <= 0)
                        {
                            continue;
                        }

                        decimal? costSnapshot = null;
                        if (lot.NetCost.HasValue && lot.NetDeducted > 0)
                        {
                            costSnapshot = -decimal.Round(
                                lot.NetCost.Value * quantity / lot.NetDeducted,
                                8,
                                MidpointRounding.AwayFromZero);
                        }

                        issue.Movements.Add(new StockMovement
                        {
                            StockMovementId = Guid.NewGuid(),
                            StockIssueId = issue.StockIssueId,
                            IngredientId = ingredientGroup.Key,
                            GoodsReceiptItemId = lot.GoodsReceiptItemId,
                            MovementType = "Return",
                            QuantityChange = quantity,
                            CookingEventRef = lot.CookingEventRef,
                            KitchenTaskRef = item.TaskId,
                            CookingCostSnapshot = costSnapshot,
                            OrderItemRef = item.OrderItemId,
                            PerformedByRef = actor,
                            Reason = itemReason,
                            CreatedAt = now
                        });

                        restockPerIngredient[ingredientGroup.Key] =
                            restockPerIngredient.GetValueOrDefault(ingredientGroup.Key) + quantity;
                        remaining -= quantity;
                        if (remaining <= 0)
                        {
                            break;
                        }
                    }
                }
            }

            if (issue.Movements.Count == 0)
            {
                return new ReturnRestockResultDTO();
            }

            foreach (var (ingredientId, restockQty) in restockPerIngredient)
            {
                var ingredient = await ingredients.GetByIdAsync(ingredientId, ct)
                    ?? throw new InventoryException(404, $"Không tìm thấy nguyên liệu '{ingredientId}'.");
                ingredient.StockQuantity += restockQty;
            }

            await repository.CreateAsync(issue, ct);

            return new ReturnRestockResultDTO
            {
                Restocked = true,
                StockIssueId = issue.StockIssueId,
                Movements = issue.Movements.Select(MapMovement).ToList()
            };
        }, ct);
    }

    public async Task<ReturnReversalResultDTO> ReverseReturn(Guid returnEventId, CancellationToken ct)
    {
        var actor = await access.RequireAsync("UnusedReturn", ct);
        InventoryValidation.Id(returnEventId);
        var reversalIssueId = DeterministicGuid($"ReturnReversal:{returnEventId:N}");

        return await transaction.ExecuteAsync(async () =>
        {
            var existingReversal = await repository.GetByIdAsync(reversalIssueId, ct);
            if (existingReversal is not null)
            {
                return new ReturnReversalResultDTO
                {
                    Reversed = true,
                    StockIssueId = existingReversal.StockIssueId,
                    Movements = existingReversal.Movements.Select(MapMovement).ToList()
                };
            }

            var originalIssue = await repository.GetByIdAsync(returnEventId, ct);
            var returnMovements = originalIssue?.Movements
                .Where(m => m.MovementType == "Return" && m.QuantityChange > 0)
                .ToList() ?? [];

            if (returnMovements.Count == 0)
            {
                return new ReturnReversalResultDTO();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var reversalIssue = new StockIssue
            {
                StockIssueId = reversalIssueId,
                CreatedByRef = actor,
                CreatedAt = now,
                Reason = $"Hoàn tác nhập kho trả món (Sự kiện: {returnEventId})",
                RequestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"Reverse:{returnEventId:N}")))
            };

            foreach (var ingredientGroup in returnMovements.GroupBy(m => m.IngredientId).OrderBy(g => g.Key))
            {
                var totalToReverse = ingredientGroup.Sum(m => m.QuantityChange);
                var ingredient = await ingredients.GetByIdAsync(ingredientGroup.Key, ct)
                    ?? throw new InventoryException(404, $"Không tìm thấy nguyên liệu '{ingredientGroup.Key}'.");

                if (ingredient.StockQuantity < totalToReverse)
                {
                    throw new InventoryException(409, $"Nguyên liệu '{ingredient.IngredientName}' không đủ tồn kho để hoàn tác trả món.");
                }

                var lotMovements = ingredientGroup
                    .Where(m => m.GoodsReceiptItemId.HasValue)
                    .GroupBy(m => m.GoodsReceiptItemId!.Value)
                    .ToList();

                if (lotMovements.Count > 0)
                {
                    var availableLots = await lots.GetAllAsync(ingredientGroup.Key, ct);
                    foreach (var lotGroup in lotMovements)
                    {
                        var targetLot = availableLots.FirstOrDefault(x => x.GoodsReceiptItemId == lotGroup.Key)
                            ?? throw new InventoryException(404, "Không tìm thấy lô hàng tương ứng để hoàn tác trả món.");
                        var lotNeeded = lotGroup.Sum(m => m.QuantityChange);
                        if (targetLot.RemainingQuantity < lotNeeded)
                        {
                            throw new InventoryException(409, $"Lô hàng '{targetLot.ReceiptCode}' không đủ số dư để hoàn tác trả món.");
                        }
                    }
                }

                ingredient.StockQuantity -= totalToReverse;
            }

            foreach (var move in returnMovements.OrderBy(m => m.StockMovementId))
            {
                reversalIssue.Movements.Add(new StockMovement
                {
                    StockMovementId = Guid.NewGuid(),
                    StockIssueId = reversalIssue.StockIssueId,
                    IngredientId = move.IngredientId,
                    GoodsReceiptItemId = move.GoodsReceiptItemId,
                    MovementType = "ReturnReversal",
                    QuantityChange = -move.QuantityChange,
                    CookingEventRef = move.CookingEventRef,
                    KitchenTaskRef = move.KitchenTaskRef,
                    CookingCostSnapshot = move.CookingCostSnapshot.HasValue ? -move.CookingCostSnapshot.Value : null,
                    OrderItemRef = move.OrderItemRef,
                    PerformedByRef = actor,
                    Reason = string.IsNullOrWhiteSpace(move.Reason)
                        ? $"Hoàn tác nhập kho trả món (Sự kiện: {returnEventId})"
                        : $"Hoàn tác {move.Reason}",
                    CreatedAt = now
                });
            }

            await repository.CreateAsync(reversalIssue, ct);

            return new ReturnReversalResultDTO
            {
                Reversed = true,
                StockIssueId = reversalIssue.StockIssueId,
                Movements = reversalIssue.Movements.Select(MapMovement).ToList()
            };
        }, ct);
    }

    private static Guid DeterministicGuid(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        return new Guid(bytes);
    }

    private const decimal MaximumCost = 9999999999999999.99m;

    private static decimal? AllocationCost(StockLotDTO lot, decimal quantity)
    {
        if (lot.PurchaseAmount is not decimal purchaseAmount || purchaseAmount < 0 || lot.ReceivedQuantity <= 0)
        {
            return null;
        }

        var ratio = quantity / lot.ReceivedQuantity;
        if (ratio > 1 && purchaseAmount > MaximumCost / ratio)
        {
            return null;
        }

        return decimal.Round(purchaseAmount * ratio, 8, MidpointRounding.AwayFromZero);
    }

    private static Dictionary<Guid, decimal> TaskCosts(IEnumerable<StockMovement> movements)
    {
        var result = new Dictionary<Guid, decimal>();
        foreach (var group in movements.Where(move => move.KitchenTaskRef.HasValue).GroupBy(move => move.KitchenTaskRef!.Value))
        {
            if (group.All(move => move.CookingCostSnapshot.HasValue))
            {
                var cost = decimal.Round(group.Sum(move => move.CookingCostSnapshot!.Value), 2, MidpointRounding.AwayFromZero);
                if (cost <= MaximumCost)
                {
                    result.Add(group.Key, cost);
                }
            }
        }

        return result;
    }

    private static CookingMovementDTO MapMovement(StockMovement m)
    {
        return new CookingMovementDTO
        {
            StockMovementId = m.StockMovementId,
            StockIssueId = m.StockIssueId,
            IngredientId = m.IngredientId,
            GoodsReceiptItemId = m.GoodsReceiptItemId,
            MovementType = m.MovementType,
            QuantityChange = m.QuantityChange,
            CookingEventRef = m.CookingEventRef,
            OrderItemRef = m.OrderItemRef,
            PerformedByRef = m.PerformedByRef,
            Reason = m.Reason,
            CreatedAt = m.CreatedAt
        };
    }

    public async Task<StockIssue> GetById(Guid id, CancellationToken ct)
    {
        await access.RequireAsync("Read", ct);
        InventoryValidation.Id(id);
        return await repository.GetByIdAsync(id, ct) ?? throw new InventoryException(404, "Không tìm thấy phiếu xuất kho.");
    }

    public async Task<string?> GetCreatorNameAsync(StockIssue issue, CancellationToken ct)
    {
        if (staffProfiles is null || issue.CreatedByRef == Guid.Empty)
        {
            return null;
        }

        var restaurantId = repository.GetRestaurantId(issue) ?? scope?.RestaurantId ?? Guid.Empty;
        if (restaurantId == Guid.Empty)
        {
            return null;
        }

        var name = await staffProfiles.GetFullNameAsync(restaurantId, issue.CreatedByRef, ct);
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }
}

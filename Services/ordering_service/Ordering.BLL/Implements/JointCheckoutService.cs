using System.Text.Json;
using Ordering.BLL.Interfaces;
using Ordering.Common.Exceptions;
using Ordering.DAL.Interfaces;
using Ordering.DAL.Models;
using Shared.Common.Billing;

namespace Ordering.BLL.Implements;

public sealed class JointCheckoutService(
    ICheckoutLockRepository locks,
    IOrderRepository orders,
    IOrderingTransaction transaction,
    ICheckoutAccess access,
    IBillingSessionClient sessions,
    ICheckoutReleaseAuthorization releaseAuthorization,
    TimeProvider clock,
    IOrderItemReturnRepository? itemReturns = null,
    ICookingInventoryClient? inventory = null, ISplitBalanceClient? splits = null) : IJointCheckoutService
{
    public async Task Execute(JointCheckoutCommand command, string operation, CancellationToken ct)
    {
        var returnsList = command.Returns ?? [];
        if (command.JointBillId == Guid.Empty || command.RestaurantId == Guid.Empty
            || command.Members is null || command.Members.Count is < 1 or > 20 || operation is not ("Freeze" or "Release" or "Bind")
            || command.Members.Any(value => value is null || value.SourceHash is null || value.TableSessionId == Guid.Empty || value.CheckoutId == Guid.Empty
                || value.SourceHash.Length != 64 || !value.SourceHash.All(Uri.IsHexDigit))
            || command.Members.Select(value => value.TableSessionId).Distinct().Count() != command.Members.Count
            || command.Members.Select(value => value.CheckoutId).Distinct().Count() != command.Members.Count
            || (operation == "Bind" && (!command.BillId.HasValue || command.BillId == Guid.Empty))
            || returnsList.Any(value => value is null || value.OrderItemId == Guid.Empty || value.Quantity <= 0
                || (value.Reason?.Trim().Length ?? 0) > 1000)
            || returnsList.Select(value => value.OrderItemId).Distinct().Count() != returnsList.Count)
        {
            throw new OrderingException(400, "Nhóm phiên thanh toán không hợp lệ.");
        }

        if (operation == "Freeze" && returnsList.Count > 0 && itemReturns is null)
        {
            throw new OrderingException(503, "Dịch vụ chưa cấu hình lưu trữ trả món.");
        }

        var actorId = Guid.Empty;
        foreach (var member in command.Members.OrderBy(value => value.TableSessionId))
        {
            var resolvedActor = await access.RequireActorAsync(member.TableSessionId, true, ct);
            if (resolvedActor != Guid.Empty)
            {
                actorId = resolvedActor;
            }

            if (await sessions.GetRestaurantIdAsync(member.TableSessionId, ct) != command.RestaurantId)
            {
                throw new OrderingException(403, "Các phiên phải thuộc cùng nhà hàng.");
            }

            if (operation == "Release")
            {
                await releaseAuthorization.RequireAsync(member.TableSessionId, member.CheckoutId, ct);
            }
        }

        await transaction.ExecuteAsync(async () =>
        {
            foreach (var member in command.Members.OrderBy(value => value.TableSessionId))
            {
                await locks.LockSessionAsync(member.TableSessionId, ct);
            }

            var lockStates = new Dictionary<Guid, (CheckoutLock? Lock, CheckoutLock? Active)>();
            foreach (var member in command.Members)
            {
                var value = await locks.GetByIdAsync(member.CheckoutId, ct);
                var active = await locks.GetActiveAsync(member.TableSessionId, ct);
                if ((value is not null && value.TableSessionRef != member.TableSessionId)
                    || (active is not null && active.CheckoutId != member.CheckoutId
                        && !(operation == "Release" && value?.ReleasedAt is not null)))
                {
                    throw new OrderingException(409, "Phiên đã thuộc yêu cầu thanh toán khác.");
                }

                lockStates[member.TableSessionId] = (value, active);
            }

            if (operation == "Freeze")
            {
                await ExecuteFreezeAsync(command, returnsList, actorId, lockStates, ct);
            }
            else if (operation == "Bind")
            {
                foreach (var member in command.Members)
                {
                    var value = lockStates[member.TableSessionId].Lock;
                    if (value is null || value.Status != "Frozen" || value.ReleasedAt.HasValue
                        || value.SourceHash != member.SourceHash
                        || (value.BillIdRef.HasValue && value.BillIdRef != command.BillId))
                    {
                        throw new OrderingException(409, "Nhóm phiên chưa được khóa với hóa đơn này.");
                    }

                    value.BillIdRef = command.BillId;
                }
            }
            else
            {
                await ExecuteReleaseAsync(command, returnsList, actorId, lockStates, ct);
            }

            return true;
        }, ct);
    }

    private async Task ExecuteFreezeAsync(
        JointCheckoutCommand command,
        IReadOnlyList<JointCheckoutReturnItem> returnsList,
        Guid actorId,
        Dictionary<Guid, (CheckoutLock? Lock, CheckoutLock? Active)> lockStates,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var paid = new Dictionary<Guid, int>();
        var memberSources = new Dictionary<Guid, List<Order>>();
        foreach (var member in command.Members)
        {
            if (splits is not null)
            {
                foreach (var entry in await splits.GetAsync(member.TableSessionId, false, ct))
                {
                    paid.Add(entry.Key, entry.Value);
                }
            }
            memberSources[member.TableSessionId] = await orders.GetForBillingTrackingAsync(member.TableSessionId, ct);
        }

        var existingReturns = itemReturns is not null
            ? await itemReturns.GetByJointBillIdAsync(command.JointBillId, ct)
            : [];

        if (existingReturns.Count > 0)
        {
            if (existingReturns.All(ret => ret.Status == "Committed")
                && command.Members.All(member => lockStates[member.TableSessionId].Lock is { Status: "Frozen", ReleasedAt: null }))
            {
                var requestedMap = returnsList.ToDictionary(ret => ret.OrderItemId, ret => ret.Quantity);
                var existingMap = existingReturns.ToDictionary(ret => ret.OrderItemId, ret => ret.Quantity);
                var returnsMatch = requestedMap.Count == existingMap.Count
                    && requestedMap.All(pair => existingMap.TryGetValue(pair.Key, out var qty) && qty == pair.Value);

                var hashesMatch = returnsMatch && command.Members.All(member =>
                {
                    var memberLock = lockStates[member.TableSessionId].Lock!;
                    var memberSource = memberSources[member.TableSessionId];
                    var committedForSession = existingReturns
                        .Where(ret => ret.TableSessionRef == member.TableSessionId)
                        .ToDictionary(ret => ret.OrderItemId, ret => ret.Quantity);
                    return memberLock.SourceHash == CheckoutLockService.Hash(memberSource, paid)
                        && CheckoutLockService.HashWithCommittedReturns(memberSource, committedForSession, paid) == member.SourceHash;
                });

                if (hashesMatch)
                {
                    return;
                }
            }

            throw new OrderingException(409, "Yêu cầu trả món đã tồn tại với trạng thái hoặc dữ liệu khác.");
        }

        foreach (var member in command.Members)
        {
            var value = lockStates[member.TableSessionId].Lock;
            if (value?.ReleasedAt is not null)
            {
                throw new OrderingException(409, "Yêu cầu đã hủy, không được sử dụng lại.");
            }

            var source = memberSources[member.TableSessionId];
            if (source.Any(order => order.Status == "PendingConfirmation")
                || CheckoutLockService.Hash(source, paid) != member.SourceHash)
            {
                throw new OrderingException(409, "Tạm tính đã thay đổi. Vui lòng xem lại trước khi lập hóa đơn.");
            }
        }

        if (returnsList.Count > 0)
        {
            await ApplyFreezeReturnsAsync(command, returnsList, actorId, now, memberSources, paid, ct);
        }

        foreach (var member in command.Members)
        {
            var value = lockStates[member.TableSessionId].Lock;
            var finalHash = returnsList.Count > 0
                ? CheckoutLockService.Hash(memberSources[member.TableSessionId], paid)
                : member.SourceHash;

            if (value is null)
            {
                value = new CheckoutLock
                {
                    CheckoutId = member.CheckoutId,
                    TableSessionRef = member.TableSessionId,
                    CreatedAt = now,
                    SourceHash = finalHash,
                    Status = "Frozen"
                };
                locks.Add(value);
                lockStates[member.TableSessionId] = (value, lockStates[member.TableSessionId].Active);
            }
            else if (value.Status != "Frozen" || value.SourceHash != finalHash)
            {
                throw new OrderingException(409, "Bản chụp gọi món không khớp.");
            }
        }
    }

    private async Task ApplyFreezeReturnsAsync(
        JointCheckoutCommand command,
        IReadOnlyList<JointCheckoutReturnItem> returnsList,
        Guid actorId,
        DateTime now,
        Dictionary<Guid, List<Order>> memberSources,
        Dictionary<Guid, int> paid,
        CancellationToken ct)
    {
        var itemsById = new Dictionary<Guid, (OrderItem Item, Guid SessionId, Guid CheckoutId)>();
        foreach (var member in command.Members)
        {
            foreach (var order in memberSources[member.TableSessionId])
            {
                foreach (var item in order.OrderItems)
                {
                    itemsById[item.OrderItemId] = (item, member.TableSessionId, member.CheckoutId);
                }
            }
        }

        var validated = new List<(JointCheckoutReturnItem Request, OrderItem Item, Guid SessionId, Guid CheckoutId)>(returnsList.Count);
        foreach (var ret in returnsList)
        {
            if (!itemsById.TryGetValue(ret.OrderItemId, out var found))
            {
                throw new OrderingException(409, "Không tìm thấy món cần trả trong phiên bàn.");
            }

            var item = found.Item;
            if (item.ComboGroupId.HasValue
                || item.Order.Status is not ("Confirmed" or "Ready" or "Served")
                || item.Status == "Cancelled")
            {
                throw new OrderingException(409, "Món ăn hiện tại không thể trả chưa dùng.");
            }

            var pendingCancellation = item.CancellationRequests
                .Where(req => req.Status == "Pending")
                .Sum(req => req.Quantity);
            var maxReturn = item.Quantity - item.CancelledQuantity - pendingCancellation - paid.GetValueOrDefault(item.OrderItemId);
            if (ret.Quantity > maxReturn)
            {
                throw new OrderingException(409, "Số lượng trả vượt quá số lượng còn có thể trả.");
            }

            validated.Add((ret, item, found.SessionId, found.CheckoutId));
        }

        var restockTasks = new List<ReturnRestockTask>();
        var createdEntities = new List<(OrderItemReturn Entity, HashSet<Guid> RestockTaskIds)>();

        foreach (var entry in validated)
        {
            var item = entry.Item;
            var snapshot = new ReturnSnapshot
            {
                OrderStatusBefore = item.Order.Status,
                ItemStatusBefore = item.Status,
                ItemCancelledQuantityBefore = item.CancelledQuantity
            };

            var remaining = entry.Request.Quantity;
            var orderedTasks = item.KitchenTasks
                .Where(task => task.Status != "Cancelled" && task.Quantity > 0)
                .OrderBy(task => task.Status switch
                {
                    "Pending" => 0,
                    "Hold" => 1,
                    "Cooking" => 2,
                    "Ready" => 3,
                    "Served" => 4,
                    _ => 5
                })
                .ThenByDescending(task => task.BatchNumber)
                .ThenBy(task => task.KitchenTaskId)
                .ToList();

            var entityRestockTaskIds = new HashSet<Guid>();
            foreach (var task in orderedTasks)
            {
                if (remaining == 0)
                {
                    break;
                }

                var originalQuantity = task.Quantity;
                var reduction = Math.Min(remaining, originalQuantity);
                var fromStatus = task.Status;

                snapshot.Tasks.Add(new ReturnTaskSnapshot
                {
                    KitchenTaskId = task.KitchenTaskId,
                    QuantityBefore = originalQuantity,
                    StatusBefore = fromStatus,
                    CookingCostSnapshotBefore = task.CookingCostSnapshot
                });

                if (reduction == originalQuantity)
                {
                    task.Status = "Cancelled";
                    if (task.CookingCostSnapshot.HasValue)
                    {
                        task.CookingCostSnapshot = 0m;
                    }
                }
                else
                {
                    if (task.CookingCostSnapshot.HasValue && originalQuantity > 0)
                    {
                        task.CookingCostSnapshot = decimal.Round(
                            task.CookingCostSnapshot.Value * (originalQuantity - reduction) / originalQuantity,
                            2,
                            MidpointRounding.AwayFromZero);
                    }

                    task.Quantity -= reduction;
                }

                task.Events.Add(new Event
                {
                    EventId = Guid.NewGuid(),
                    KitchenTaskId = task.KitchenTaskId,
                    FromStatus = fromStatus,
                    ToStatus = task.Status,
                    ActorUserRef = actorId,
                    OccurredAt = now
                });

                if (fromStatus is "Cooking" or "Ready" or "Served")
                {
                    restockTasks.Add(new ReturnRestockTask(
                        task.KitchenTaskId,
                        item.OrderItemId,
                        item.NameSnapshot,
                        originalQuantity,
                        reduction));
                    entityRestockTaskIds.Add(task.KitchenTaskId);
                }

                remaining -= reduction;
            }

            item.CancelledQuantity += entry.Request.Quantity;
            if (item.CancelledQuantity == item.Quantity)
            {
                item.Status = "Cancelled";
            }

            RecomputeOrderStatus(item.Order);

            var entity = new OrderItemReturn
            {
                OrderItemReturnId = Guid.NewGuid(),
                JointBillId = command.JointBillId,
                CheckoutId = entry.CheckoutId,
                OrderItemId = entry.Request.OrderItemId,
                TableSessionRef = entry.SessionId,
                Quantity = entry.Request.Quantity,
                Reason = entry.Request.Reason?.Trim() ?? string.Empty,
                Status = "Committed",
                InventoryRestockId = command.JointBillId,
                InventoryRestocked = false,
                SnapshotJson = JsonSerializer.Serialize(snapshot),
                CreatedByRef = actorId,
                CreatedAt = now
            };
            itemReturns!.Add(entity);
            createdEntities.Add((entity, entityRestockTaskIds));
        }

        if (restockTasks.Count > 0 && inventory is not null)
        {
            var restocked = await inventory.RestockForReturnAsync(command.JointBillId, restockTasks, ct);
            if (restocked)
            {
                foreach (var created in createdEntities)
                {
                    if (created.RestockTaskIds.Count > 0)
                    {
                        created.Entity.InventoryRestocked = true;
                    }
                }
            }
        }
    }

    private async Task ExecuteReleaseAsync(
        JointCheckoutCommand command,
        IReadOnlyList<JointCheckoutReturnItem> returnsList,
        Guid actorId,
        Dictionary<Guid, (CheckoutLock? Lock, CheckoutLock? Active)> lockStates,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var committedReturns = itemReturns is not null
            ? await itemReturns.GetCommittedByJointBillIdAsync(command.JointBillId, ct)
            : [];

        var shouldReverseInventory = returnsList.Count > 0 || committedReturns.Any(ret => ret.InventoryRestocked);

        if (committedReturns.Count > 0)
        {
            var sessionIds = committedReturns.Select(ret => ret.TableSessionRef).Distinct().ToList();
            var itemsById = new Dictionary<Guid, OrderItem>();
            var touchedOrders = new HashSet<Order>();

            foreach (var sessionId in sessionIds)
            {
                var sessionOrders = await orders.GetForBillingTrackingAsync(sessionId, ct);
                foreach (var order in sessionOrders)
                {
                    foreach (var item in order.OrderItems)
                    {
                        itemsById[item.OrderItemId] = item;
                    }
                }
            }

            foreach (var ret in committedReturns)
            {
                if (!itemsById.TryGetValue(ret.OrderItemId, out var item))
                {
                    throw new OrderingException(409, "Không tìm thấy món cần hoàn tác trả lại.");
                }

                var snapshot = JsonSerializer.Deserialize<ReturnSnapshot>(ret.SnapshotJson)
                    ?? throw new OrderingException(409, "Dữ liệu chụp trả món không hợp lệ.");

                var tasksById = item.KitchenTasks.ToDictionary(task => task.KitchenTaskId);
                foreach (var snapTask in snapshot.Tasks)
                {
                    if (!tasksById.TryGetValue(snapTask.KitchenTaskId, out var task))
                    {
                        throw new OrderingException(409, "Không tìm thấy nhiệm vụ bếp cần hoàn tác trả món.");
                    }

                    var fromStatus = task.Status;
                    task.Quantity = snapTask.QuantityBefore;
                    task.Status = snapTask.StatusBefore;
                    task.CookingCostSnapshot = snapTask.CookingCostSnapshotBefore;
                    task.Events.Add(new Event
                    {
                        EventId = Guid.NewGuid(),
                        KitchenTaskId = task.KitchenTaskId,
                        FromStatus = fromStatus,
                        ToStatus = snapTask.StatusBefore,
                        ActorUserRef = actorId,
                        OccurredAt = now
                    });
                }

                item.CancelledQuantity = Math.Max(0, item.CancelledQuantity - ret.Quantity);
                item.Status = snapshot.ItemStatusBefore;
                touchedOrders.Add(item.Order);

                ret.Status = "Reversed";
                ret.ReversedByRef = actorId;
                ret.ReversedAt = now;
            }

            foreach (var order in touchedOrders)
            {
                RecomputeOrderStatus(order);
            }
        }

        if (shouldReverseInventory && inventory is not null)
        {
            await inventory.ReverseReturnAsync(command.JointBillId, ct);
        }

        foreach (var member in command.Members)
        {
            var value = lockStates[member.TableSessionId].Lock;
            if (value is null)
            {
                value = new CheckoutLock
                {
                    CheckoutId = member.CheckoutId,
                    TableSessionRef = member.TableSessionId,
                    CreatedAt = now
                };
                locks.Add(value);
            }

            value.Status = "Released";
            value.ReleasedAt ??= now;
        }
    }

    private static void RecomputeOrderStatus(Order order)
    {
        if (order.OrderItems.All(line => line.Status == "Cancelled"))
        {
            order.Status = "Cancelled";
            return;
        }

        if (order.Status == "PendingConfirmation")
        {
            return;
        }

        var active = order.OrderItems.Where(line => line.Status != "Cancelled").ToArray();
        if (active.All(line => line.Status == "Served"))
        {
            order.Status = "Served";
        }
        else if (active.All(line => line.Status is "Ready" or "Served"))
        {
            order.Status = "Ready";
        }
        else
        {
            order.Status = "Confirmed";
        }
    }

    private sealed class ReturnSnapshot
    {
        public string OrderStatusBefore { get; set; } = string.Empty;
        public string ItemStatusBefore { get; set; } = string.Empty;
        public int ItemCancelledQuantityBefore { get; set; }
        public List<ReturnTaskSnapshot> Tasks { get; set; } = [];
    }

    private sealed class ReturnTaskSnapshot
    {
        public Guid KitchenTaskId { get; set; }
        public int QuantityBefore { get; set; }
        public string StatusBefore { get; set; } = string.Empty;
        public decimal? CookingCostSnapshotBefore { get; set; }
    }
}

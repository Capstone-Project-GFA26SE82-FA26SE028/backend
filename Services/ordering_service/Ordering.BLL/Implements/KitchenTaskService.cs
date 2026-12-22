using Ordering.BLL.Interfaces;
using Ordering.Common.DTOs;
using Ordering.Common.Exceptions;
using Ordering.DAL.Interfaces;
using Ordering.DAL.Models;

namespace Ordering.BLL.Implements;

public sealed class KitchenTaskService(
    IKitchenTaskRepository repository,
    IOrderingTransaction transaction,
    IKitchenStationAccess access,
    ICookingInventoryClient cookingClient,
    TimeProvider clock,
    ICheckoutLockRepository checkouts) : IKitchenTaskService
{
    private const int LatePendingThresholdMinutes = 10;

    public async Task<KitchenTaskPageDTO> GetAll(
        int page,
        int pageSize,
        Guid? stationId,
        string? status,
        Guid? orderId,
        Guid? sessionId,
        CancellationToken ct)
    {
        var (_, allowedStations) = await RequireActorAndStationScopeAsync(ct);
        EnsureStationScope(stationId, allowedStations, "Bạn không có quyền xem nhiệm vụ của trạm bếp này.");

        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
        {
            throw new OrderingException(400, "Phân trang không hợp lệ.");
        }

        var (items, total) = await repository.GetPageAsync(
            page,
            pageSize,
            stationId,
            status,
            orderId,
            sessionId,
            ct,
            allowedStations);

        return new KitchenTaskPageDTO
        {
            Items = items.Select(Map).ToList(),
            TotalCount = total,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<KitchenTaskDTO> GetById(Guid id, CancellationToken ct)
    {
        var (_, allowedStations) = await RequireActorAndStationScopeAsync(ct);

        if (id == Guid.Empty)
        {
            throw new OrderingException(400, "Mã nhiệm vụ bếp không hợp lệ.");
        }

        var task = await repository.GetByIdAsync(id, ct)
            ?? throw new OrderingException(404, "Không tìm thấy nhiệm vụ bếp.");

        EnsureTaskStationAccess(task, allowedStations, "Bạn không có quyền xem nhiệm vụ của trạm bếp này.");

        return Map(task);
    }

    public async Task<KitchenTaskDTO> SetStatus(Guid id, string status, string? version, CancellationToken ct)
    {
        var (actorId, allowedStations) = await RequireActorAndStationScopeAsync(ct);

        if (id == Guid.Empty)
        {
            throw new OrderingException(400, "Mã nhiệm vụ bếp không hợp lệ.");
        }

        if (string.IsNullOrWhiteSpace(status))
        {
            throw new OrderingException(400, "Trạng thái là bắt buộc.");
        }

        // Acquire session locks before loading mutable task/order state or deducting inventory.
        var sessions = await repository.GetSessionIdsAsync([id], ct);
        return await transaction.ExecuteAsync(async () =>
        {
            foreach (var session in sessions)
            {
                await checkouts.LockSessionAsync(session, ct);
            }

            var task = await repository.GetByIdForUpdateAsync(id, ct)
                ?? throw new OrderingException(404, "Không tìm thấy nhiệm vụ bếp.");

            EnsureTaskStationAccess(task, allowedStations, "Bạn chỉ có thể xử lý món thuộc trạm bếp được phân công.");
            RequireLockedSession(task, sessions);
            if (!string.IsNullOrEmpty(version))
            {
                var expected = Convert.FromBase64String(version);
                if (task.Version is not null && !task.Version.SequenceEqual(expected))
                {
                    throw new OrderingException(409, "Nhiệm vụ bếp đã thay đổi. Vui lòng tải lại trước khi cập nhật.");
                }
            }

            if (string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase)
                && task.OrderItem?.Order?.TableSessionRef is Guid sessionId)
            {
                await checkouts.LockSessionAsync(sessionId, ct);
                if ((await checkouts.GetActiveAsync(sessionId, ct))?.Status == "Frozen")
                {
                    throw new OrderingException(409, "Thanh toán đã khóa món ăn này. Vui lòng hủy yêu cầu thanh toán trước khi hủy món.");
                }
            }

            RequireNoPendingCancellation(task);
            var now = clock.GetUtcNow().UtcDateTime;
            var fromStatus = task.Status;
            var eventId = Guid.NewGuid();

            if (string.Equals(status, "Cooking", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(task.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                {
                    throw new OrderingException(400, $"Không thể bắt đầu chế biến nhiệm vụ đang ở trạng thái '{task.Status}'. Phải ở trạng thái 'Pending'.");
                }

                RequireOnlineKitchen(task, "Cooking");
                var costs = await cookingClient.DeductCookingIngredientsAsync(eventId, [task], ct);
                task.CookingCostSnapshot = costs.TryGetValue(task.KitchenTaskId, out var cost) ? cost : null;
                if (IsOnline(task))
                {
                    task.OrderItem!.Order.Status = "Cooking";
                }

                task.Status = "Cooking";
                task.CookingAt = now;
                if (task.OrderItem is not null)
                {
                    task.OrderItem.Status = "Cooking";
                }
            }
            else if (string.Equals(status, "Ready", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(task.Status, "Cooking", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(task.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                {
                    throw new OrderingException(400, $"Không thể đánh dấu sẵn sàng cho nhiệm vụ đang ở trạng thái '{task.Status}'.");
                }

                RequireOnlineKitchen(task, "Ready");
                task.Status = "Ready";
                task.ReadyAt = now;
                if (task.CookingAt is null)
                {
                    task.CookingAt = now;
                }

                if (task.OrderItem is not null)
                {
                    task.OrderItem.Status = "Ready";
                }
            }
            else if (string.Equals(status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            {
                if (IsOnline(task))
                {
                    throw new OrderingException(409, "Không thể hủy đơn hàng trực tuyến đã được chấp nhận thông qua tác vụ bếp.");
                }

                if (!string.Equals(task.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                {
                    throw new OrderingException(400, $"Không thể hủy nhiệm vụ bếp ở trạng thái '{task.Status}'. Chỉ có thể hủy nhiệm vụ đang ở trạng thái 'Pending'.");
                }

                throw new OrderingException(409, "Vui lòng dùng API hủy món của nhà hàng và cung cấp số lượng, lý do hủy.");
            }
            else
            {
                throw new OrderingException(400, $"Trạng thái đích '{status}' không hợp lệ.");
            }

            task.Events.Add(new Event
            {
                EventId = eventId,
                KitchenTaskId = task.KitchenTaskId,
                FromStatus = fromStatus,
                ToStatus = task.Status,
                ActorUserRef = actorId,
                OccurredAt = now
            });

            if (string.Equals(status, "Ready", StringComparison.OrdinalIgnoreCase))
            {
                FinalizeReadyTaskOrder(task, actorId, now);
            }

            return Map(task);
        }, ct);
    }

    public async Task<KitchenTaskDTO> SetPriority(Guid id, int priority, string? version, CancellationToken ct)
    {
        var (_, allowedStations) = await RequireActorAndStationScopeAsync(ct);

        if (id == Guid.Empty)
        {
            throw new OrderingException(400, "Mã nhiệm vụ bếp không hợp lệ.");
        }

        if (priority < 0)
        {
            throw new OrderingException(400, "Mức độ ưu tiên không được là số âm.");
        }

        return await transaction.ExecuteAsync(async () =>
        {
            var task = await repository.GetByIdForUpdateAsync(id, ct)
                ?? throw new OrderingException(404, "Không tìm thấy nhiệm vụ bếp.");

            EnsureTaskStationAccess(task, allowedStations, "Bạn chỉ có thể điều chỉnh ưu tiên cho món thuộc trạm bếp được phân công.");

            if (!string.IsNullOrEmpty(version))
            {
                var expected = Convert.FromBase64String(version);
                if (task.Version is not null && !task.Version.SequenceEqual(expected))
                {
                    throw new OrderingException(409, "Nhiệm vụ bếp đã thay đổi. Vui lòng tải lại trước khi cập nhật.");
                }
            }

            task.Priority = priority;
            return Map(task);
        }, ct);
    }

    public async Task<KitchenSummaryDTO> GetSummary(Guid? stationId, CancellationToken ct)
    {
        var (_, allowedStations) = await RequireActorAndStationScopeAsync(ct);
        EnsureStationScope(stationId, allowedStations, "Bạn không có quyền xem thống kê của trạm bếp này.");

        var (pending, cooking, ready, avgMinutes) = await repository.GetSummaryAsync(stationId, ct, allowedStations);

        return new KitchenSummaryDTO
        {
            PendingCount = pending,
            CookingCount = cooking,
            ReadyCount = ready,
            AvgCookingTimeMinutes = avgMinutes
        };
    }

    public async Task<List<KitchenBatchGroupDTO>> GetBatches(Guid? stationId, CancellationToken ct)
    {
        var (_, allowedStations) = await RequireActorAndStationScopeAsync(ct);
        EnsureStationScope(stationId, allowedStations, "Bạn không có quyền xem mẻ nấu của trạm bếp này.");
        var tasks = await repository.GetPendingForBatchesAsync(stationId, ct, allowedStations);
        var lateCutoff = clock.GetUtcNow().UtcDateTime.AddMinutes(-LatePendingThresholdMinutes);

        var groups = tasks
            .GroupBy(t => new
            {
                t.OrderItem.ItemRef,
                t.KitchenStationId,
                VariantKey = BuildBatchVariantKey(t.OrderItem)
            })
            .Select(g =>
            {
                var orderedTasks = g
                    .OrderBy(t => OrderingRules.Utc(t.QueuedAt).UtcDateTime)
                    .ThenBy(t => t.KitchenTaskId)
                    .ToList();
                var first = orderedTasks[0];
                var earliestQueuedAt = OrderingRules.Utc(first.QueuedAt).UtcDateTime;
                var hasLateTask = earliestQueuedAt <= lateCutoff;
                var maxPriority = orderedTasks.Max(t => t.Priority);

                return new
                {
                    HasLateTask = hasLateTask,
                    EarliestQueuedAt = earliestQueuedAt,
                    MaxPriority = maxPriority,
                    Batch = new KitchenBatchGroupDTO
                    {
                        ItemId = g.Key.ItemRef,
                        ItemName = first.OrderItem?.NameSnapshot ?? string.Empty,
                        KitchenStationId = g.Key.KitchenStationId,
                        KitchenStationName = first.KitchenStation?.KitchenStationName ?? string.Empty,
                        TotalQuantity = orderedTasks.Sum(x => x.Quantity),
                        Tasks = orderedTasks.Select(t => new KitchenBatchItemDTO
                        {
                            KitchenTaskId = t.KitchenTaskId,
                            OrderId = t.OrderItem.OrderId,
                            OrderNumber = t.OrderItem.Order?.OrderNumber ?? string.Empty,
                            TableCode = t.OrderItem.Order?.TableSessionRef.ToString() ?? string.Empty,
                            Quantity = t.Quantity,
                            Note = BuildBatchNote(t.OrderItem),
                            Priority = t.Priority,
                            EstimatedMinutes = t.EstimatedMinutes,
                            QueuedAt = OrderingRules.Utc(t.QueuedAt).UtcDateTime
                        }).ToList()
                    }
                };
            })
            .OrderByDescending(x => x.HasLateTask)
            .ThenBy(x => x.HasLateTask ? x.EarliestQueuedAt : DateTime.MaxValue)
            .ThenByDescending(x => x.MaxPriority)
            .ThenByDescending(x => x.Batch.TotalQuantity)
            .ThenBy(x => x.EarliestQueuedAt)
            .Select(x => x.Batch)
            .ToList();

        return groups;
    }

    private static string BuildBatchVariantKey(OrderItem? item)
    {
        if (item is null)
        {
            return string.Empty;
        }

        var normalizedNote = (item.Note ?? string.Empty).Trim().ToLowerInvariant();
        var options = (item.OrderItemOptions ?? [])
            .OrderBy(o => o.OptionRef)
            .ThenBy(o => o.NameSnapshot, StringComparer.OrdinalIgnoreCase)
            .Select(o => $"{o.OptionRef}:{o.Quantity}");

        return $"{normalizedNote}||{string.Join("|", options)}";
    }

    private static string? BuildBatchNote(OrderItem? item)
    {
        if (item is null)
        {
            return null;
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.Note))
        {
            parts.Add(item.Note.Trim());
        }

        foreach (var option in (item.OrderItemOptions ?? [])
            .OrderBy(o => o.NameSnapshot, StringComparer.OrdinalIgnoreCase))
        {
            parts.Add($"{option.Quantity} \u00d7 {option.NameSnapshot}");
        }

        return parts.Count > 0 ? string.Join("\n", parts) : null;
    }

    public async Task<(int AffectedCount, string Status)> StartBatch(List<Guid> taskIds, CancellationToken ct)
    {
        var (actorId, allowedStations) = await RequireActorAndStationScopeAsync(ct);
        if (taskIds is null || taskIds.Count == 0)
        {
            throw new OrderingException(400, "Cung cấp ít nhất một mã nhiệm vụ bếp để bắt đầu chế biến.");
        }

        // Acquire session locks before loading mutable task/order state or deducting inventory.
        var sessions = await repository.GetSessionIdsAsync(taskIds, ct);
        return await transaction.ExecuteAsync(async () =>
        {
            foreach (var session in sessions)
            {
                await checkouts.LockSessionAsync(session, ct);
            }

            var tasks = await repository.GetByIdsForUpdateAsync(taskIds, ct);
            foreach (var current in tasks)
            {
                RequireLockedSession(current, sessions);
                EnsureTaskStationAccess(current, allowedStations, "Bạn chỉ có thể xử lý mẻ nấu thuộc trạm bếp được phân công.");
            }
            var pendingTasks = tasks
                .Where(t => string.Equals(t.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (pendingTasks.Count == 0)
            {
                return (0, "Cooking");
            }

            foreach (var task in pendingTasks)
            {
                RequireNoPendingCancellation(task);
                RequireOnlineKitchen(task, "Cooking");
            }

            var batchEventId = Guid.NewGuid();
            var costs = await cookingClient.DeductCookingIngredientsAsync(batchEventId, pendingTasks, ct);

            var now = clock.GetUtcNow().UtcDateTime;
            int count = 0;

            foreach (var task in pendingTasks)
            {
                task.CookingCostSnapshot = costs.TryGetValue(task.KitchenTaskId, out var cost) ? cost : null;
                if (IsOnline(task))
                {
                    task.OrderItem!.Order.Status = "Cooking";
                }

                task.Status = "Cooking";
                task.CookingAt = now;
                if (task.OrderItem is not null)
                {
                    task.OrderItem.Status = "Cooking";
                }

                task.Events.Add(new Event
                {
                    EventId = Guid.NewGuid(),
                    KitchenTaskId = task.KitchenTaskId,
                    FromStatus = "Pending",
                    ToStatus = "Cooking",
                    ActorUserRef = actorId,
                    OccurredAt = now
                });
                count++;
            }

            return (count, "Cooking");
        }, ct);
    }

    public async Task<(int AffectedCount, string Status)> CompleteBatch(List<Guid> taskIds, CancellationToken ct)
    {
        var (actorId, allowedStations) = await RequireActorAndStationScopeAsync(ct);
        if (taskIds is null || taskIds.Count == 0)
        {
            throw new OrderingException(400, "Cung cấp ít nhất một mã nhiệm vụ bếp để hoàn thành.");
        }

        // Acquire session locks before loading mutable task/order state or deducting inventory.
        var sessions = await repository.GetSessionIdsAsync(taskIds, ct);
        return await transaction.ExecuteAsync(async () =>
        {
            foreach (var session in sessions)
            {
                await checkouts.LockSessionAsync(session, ct);
            }

            var tasks = await repository.GetByIdsForUpdateAsync(taskIds, ct);
            foreach (var current in tasks)
            {
                RequireLockedSession(current, sessions);
                EnsureTaskStationAccess(current, allowedStations, "Bạn chỉ có thể xử lý mẻ nấu thuộc trạm bếp được phân công.");
            }
            var now = clock.GetUtcNow().UtcDateTime;
            int count = 0;

            foreach (var task in tasks)
            {
                if (string.Equals(task.Status, "Cooking", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(task.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                {
                    RequireNoPendingCancellation(task);
                    RequireOnlineKitchen(task, "Ready");
                    var fromStatus = task.Status;
                    task.Status = "Ready";
                    task.ReadyAt = now;
                    if (task.CookingAt is null)
                    {
                        task.CookingAt = now;
                    }

                    if (task.OrderItem is not null)
                    {
                        task.OrderItem.Status = "Ready";
                    }

                    task.Events.Add(new Event
                    {
                        EventId = Guid.NewGuid(),
                        KitchenTaskId = task.KitchenTaskId,
                        FromStatus = fromStatus,
                        ToStatus = "Ready",
                        ActorUserRef = actorId,
                        OccurredAt = now
                    });
                    FinalizeReadyTaskOrder(task, actorId, now);
                    count++;
                }
            }

            return (count, "Ready");
        }, ct);
    }

    public async Task<KitchenTaskDTO> RemakeTask(Guid id, string reason, CancellationToken ct)
    {
        var (actorId, allowedStations) = await RequireActorAndStationScopeAsync(ct);
        if (id == Guid.Empty)
        {
            throw new OrderingException(400, "Mã nhiệm vụ bếp không hợp lệ.");
        }

        var sessions = await repository.GetSessionIdsAsync([id], ct);
        return await transaction.ExecuteAsync(async () =>
        {
            foreach (var session in sessions)
            {
                await checkouts.LockSessionAsync(session, ct);
            }
            var task = await repository.GetByIdForUpdateAsync(id, ct)
                ?? throw new OrderingException(404, "Không tìm thấy nhiệm vụ bếp.");

            EnsureTaskStationAccess(task, allowedStations, "Bạn chỉ có thể làm lại món thuộc trạm bếp được phân công.");
            RequireLockedSession(task, sessions);
            if (IsOnline(task))
            {
                throw new OrderingException(409, "Luồng đặt mang đi online chưa hỗ trợ thao tác làm lại món.");
            }

            if (task.OrderItem?.Status == "Cancelled" && task.OrderItem.Order?.TableSessionRef is Guid sessionId)
            {
                await checkouts.LockSessionAsync(sessionId, ct);
                if ((await checkouts.GetActiveAsync(sessionId, ct))?.Status == "Frozen")
                {
                    throw new OrderingException(409, "Không thể khôi phục món đã hủy trong lúc đang khóa thanh toán.");
                }
            }

            var fromStatus = task.Status;
            task.Status = "Cancelled";
            var now = clock.GetUtcNow().UtcDateTime;

            task.Events.Add(new Event
            {
                EventId = Guid.NewGuid(),
                KitchenTaskId = task.KitchenTaskId,
                FromStatus = fromStatus,
                ToStatus = "Cancelled",
                ActorUserRef = actorId,
                OccurredAt = now
            });

            var remakeReason = string.IsNullOrWhiteSpace(reason) ? "Làm lại do sự cố bếp" : reason.Trim();
            var newTask = new KitchenTask
            {
                KitchenTaskId = Guid.NewGuid(),
                KitchenStationId = task.KitchenStationId,
                OrderItemId = task.OrderItemId,
                BatchNumber = 1,
                Quantity = task.Quantity,
                Status = "Pending",
                Priority = 999,
                EstimatedMinutes = task.EstimatedMinutes,
                QueuedAt = now,
                Events = new List<Event>
                {
                    new Event
                    {
                        EventId = Guid.NewGuid(),
                        ToStatus = "Pending",
                        ActorUserRef = actorId,
                        OccurredAt = now
                    }
                }
            };

            if (task.OrderItem is not null)
            {
                task.OrderItem.Status = "Pending";
                task.OrderItem.Note = string.IsNullOrEmpty(task.OrderItem.Note)
                    ? $"[LÀM LẠI] {remakeReason}"
                    : $"{task.OrderItem.Note} [LÀM LẠI] {remakeReason}";
            }

            repository.Create(newTask);
            return Map(newTask);
        }, ct);
    }

    public async Task<FireCourseResultDTO> FireCourse(Guid sessionId, Guid? orderId, string course, CancellationToken ct)
    {
        var (actorId, allowedStations) = await RequireActorAndStationScopeAsync(ct);
        if (sessionId == Guid.Empty)
        {
            throw new OrderingException(400, "Mã phiên bàn không hợp lệ.");
        }

        return await transaction.ExecuteAsync(async () =>
        {
            await checkouts.LockSessionAsync(sessionId, ct);
            var holdTasks = await repository.GetHoldTasksAsync(sessionId, orderId, ct);
            if (allowedStations is not null)
            {
                var totalHold = holdTasks.Count;
                holdTasks = holdTasks.Where(t => allowedStations.Contains(t.KitchenStationId)).ToList();
                if (totalHold > 0 && holdTasks.Count == 0)
                {
                    throw new OrderingException(403, "Bạn chỉ có thể kích hoạt món thuộc trạm bếp được phân công.");
                }
            }
            var now = clock.GetUtcNow().UtcDateTime;
            int count = 0;

            foreach (var task in holdTasks)
            {
                task.Status = "Pending";
                task.Priority = 85;
                task.QueuedAt = now;
                if (task.OrderItem is not null)
                {
                    task.OrderItem.Status = "Pending";
                }

                task.Events.Add(new Event
                {
                    EventId = Guid.NewGuid(),
                    KitchenTaskId = task.KitchenTaskId,
                    FromStatus = "Hold",
                    ToStatus = "Pending",
                    ActorUserRef = actorId,
                    OccurredAt = now
                });
                count++;
            }

            return new FireCourseResultDTO
            {
                ActivatedCount = count,
                Message = count > 0
                    ? $"Đã kích hoạt {count} món '{course ?? "Tráng miệng"}' cho bếp chế biến."
                    : "Không có món nào đang ở trạng thái giữ (Hold) cần kích hoạt."
            };
        }, ct);
    }

    private async Task<(Guid ActorId, IReadOnlyList<Guid>? AllowedStations)> RequireActorAndStationScopeAsync(CancellationToken ct)
    {
        var actor = await access.RequireKitchenTaskActorAsync(ct);
        repository.SetOnlineRestaurantScope(await access.GetOnlineRestaurantIdsAsync(ct));
        IReadOnlyList<Guid>? allowedStations = string.Equals(actor.RoleId, "kitchen", StringComparison.Ordinal)
            ? await repository.GetAssignedStationIdsAsync(actor.UserId, ct)
            : null;
        return (actor.UserId, allowedStations);
    }

    private static void EnsureStationScope(Guid? requestedStationId, IReadOnlyList<Guid>? allowedStations, string message)
    {
        if (allowedStations is not null
            && requestedStationId.HasValue
            && requestedStationId.Value != Guid.Empty
            && !allowedStations.Contains(requestedStationId.Value))
        {
            throw new OrderingException(403, message);
        }
    }

    private static void EnsureTaskStationAccess(KitchenTask task, IReadOnlyList<Guid>? allowedStations, string message)
    {
        if (allowedStations is not null && !allowedStations.Contains(task.KitchenStationId))
        {
            throw new OrderingException(403, message);
        }
    }

    private static bool IsOnline(KitchenTask task)
    {
        return task.OrderItem?.Order is { Channel: "Takeaway", CustomerUserRef: not null, TableSessionRef: null };
    }

    private static void RequireNoPendingCancellation(KitchenTask task)
    {
        if (task.Status is "Pending" or "Hold"
            && task.OrderItem.CancellationRequests.Any(request => request.Status == "Pending"))
        {
            throw new OrderingException(409, "Món đang có yêu cầu hủy; cần xử lý trước khi tiếp tục chế biến.");
        }
    }

    private static void RequireOnlineKitchen(KitchenTask task, string target)
    {
        if (IsOnline(task) && (task.OrderItem!.Order.PaymentStatus != "Paid"
            || task.OrderItem.Order.CancellationRequested
            || task.OrderItem.Order.Status is not ("Accepted" or "Cooking" or "ReadyForPickup")
            || (target == "Ready" && task.Status != "Cooking")))
        {
            throw new OrderingException(409, "Đơn hàng trực tuyến phải được chấp nhận và xác nhận thanh toán; trạng thái chế biến phải theo thứ tự chờ chế biến → đang chế biến → sẵn sàng.");
        }
    }

    private KitchenTaskDTO Map(KitchenTask task)
    {
        var effectiveStatus = string.Equals(task.OrderItem?.Status, "Served", StringComparison.OrdinalIgnoreCase)
            ? "Served"
            : task.Status;

        return new KitchenTaskDTO
        {
            Channel = task.OrderItem?.Order?.Channel ?? "DineIn",
            CustomerUserId = task.OrderItem?.Order?.CustomerUserRef,
            OrderStatus = task.OrderItem?.Order?.Status,
            KitchenTaskId = task.KitchenTaskId,
            KitchenStationId = task.KitchenStationId,
            KitchenStationCode = task.KitchenStation?.KitchenStationCode ?? string.Empty,
            KitchenStationName = task.KitchenStation?.KitchenStationName ?? string.Empty,
            OrderItemId = task.OrderItemId,
            OrderId = task.OrderItem?.OrderId ?? Guid.Empty,
            OrderNumber = task.OrderItem?.Order?.OrderNumber ?? string.Empty,
            TableSessionId = task.OrderItem?.Order?.TableSessionRef,
            OriginalTableId = task.OrderItem?.OriginalTableRef,
            ItemId = task.OrderItem?.ItemRef ?? Guid.Empty,
            NameSnapshot = task.OrderItem?.NameSnapshot ?? string.Empty,
            Quantity = task.Quantity,
            Note = task.OrderItem?.Note,
            Status = effectiveStatus,
            Priority = task.Priority,
            QueuedAt = OrderingRules.Utc(task.QueuedAt).UtcDateTime,
            CookingAt = task.CookingAt.HasValue ? OrderingRules.Utc(task.CookingAt.Value).UtcDateTime : null,
            ReadyAt = task.ReadyAt.HasValue ? OrderingRules.Utc(task.ReadyAt.Value).UtcDateTime : null,
            EstimatedMinutes = task.EstimatedMinutes,
            DueAt = task.CookingAt.HasValue && task.EstimatedMinutes.HasValue && task.EstimatedMinutes.Value > 0
                ? OrderingRules.Utc(task.CookingAt.Value).UtcDateTime.AddMinutes(task.EstimatedMinutes.Value)
                : null,
            IsLate = task.CookingAt.HasValue && !task.ReadyAt.HasValue
                && task.EstimatedMinutes.HasValue && task.EstimatedMinutes.Value > 0
                && task.CookingAt.Value.AddMinutes(task.EstimatedMinutes.Value) < clock.GetUtcNow().UtcDateTime,
            Version = task.Version is not null ? Convert.ToBase64String(task.Version) : string.Empty,
            Options = task.OrderItem?.OrderItemOptions?.Select(o => new KitchenTaskOptionDTO
            {
                OptionId = o.OptionRef,
                Name = o.NameSnapshot,
                Quantity = o.Quantity
            }).ToList() ?? []
        };
    }

    private static void RequireLockedSession(KitchenTask task, IReadOnlyCollection<Guid> sessions)
    {
        if (task.OrderItem?.Order?.TableSessionRef is Guid current && !sessions.Contains(current))
        {
            throw new OrderingException(409, "Món vừa được chuyển bàn. Vui lòng tải lại trước khi xử lý.");
        }
    }

    private static void FinalizeReadyTaskOrder(KitchenTask task, Guid actorId, DateTime now)
    {
        var order = task.OrderItem?.Order;
        if (order is null)
        {
            return;
        }

        var allReady = order.OrderItems.All(
            item => item.Status is "Ready" or "Served" or "Cancelled");
        if (!allReady)
        {
            return;
        }

        if (!IsOnline(task))
        {
            order.Status = "Ready";
            return;
        }

        order.Status = "ReadyForPickup";
        order.ReadyForPickupAt = now;

        if (!string.Equals(order.FulfillmentType, "Delivery", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(order.OrderDelivery?.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var item in order.OrderItems)
        {
            item.Status = "Served";
            foreach (var itemTask in item.KitchenTasks.Where(value => value.Status == "Ready"))
            {
                itemTask.Status = "Served";
                itemTask.Events.Add(new Event
                {
                    EventId = Guid.NewGuid(),
                    KitchenTaskId = itemTask.KitchenTaskId,
                    FromStatus = "Ready",
                    ToStatus = "Served",
                    ActorUserRef = actorId,
                    OccurredAt = now
                });
            }
        }

        order.Status = "Completed";
        order.CompletedAt = now;
    }
}


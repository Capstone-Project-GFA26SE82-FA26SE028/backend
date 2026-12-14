using Backend.Contracts.Ordering;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Ordering.BLL.Interfaces;
using Ordering.DAL.Models;

namespace Ordering.API.GrpcServices;

public sealed class KitchenTaskGrpcService(
    IKitchenTaskService service,
    OrderingDbContext? db = null) : KitchenTaskGrpc.KitchenTaskGrpcBase
{
    public override async Task<KitchenTaskPage> GetAll(KitchenTaskListRequest request, ServerCallContext context)
    {
        Guid? stationId = request.HasKitchenStationId && Guid.TryParse(request.KitchenStationId, out var parsedStation)
            ? parsedStation : null;
        Guid? orderId = request.HasOrderId && Guid.TryParse(request.OrderId, out var parsedOrder)
            ? parsedOrder : null;
        Guid? sessionId = request.HasTableSessionId && Guid.TryParse(request.TableSessionId, out var parsedSession)
            ? parsedSession : null;

        var page = await service.GetAll(
            request.Page,
            request.PageSize,
            stationId,
            request.HasStatus ? request.Status : null,
            orderId,
            sessionId,
            context.CancellationToken);

        var reply = new KitchenTaskPage
        {
            TotalCount = page.TotalCount,
            Page = page.Page,
            PageSize = page.PageSize
        };
        reply.Items.AddRange(page.Items.Select(OrderingMapping.Map));
        return reply;
    }

    public override async Task<KitchenTaskInfo> GetById(KitchenTaskIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.GetById(
            Guid.Parse(request.Id),
            context.CancellationToken));
    }

    public override async Task<KitchenTaskInfo> SetStatus(KitchenTaskStatusRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.SetStatus(
            Guid.Parse(request.Id),
            request.Status,
            request.HasVersion ? request.Version : null,
            context.CancellationToken));
    }

    public override async Task<KitchenTaskInfo> SetPriority(KitchenTaskPriorityRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.SetPriority(
            Guid.Parse(request.Id),
            request.Priority,
            request.HasVersion ? request.Version : null,
            context.CancellationToken));
    }

    public override async Task<KitchenSummaryReply> GetSummary(KitchenSummaryRequest request, ServerCallContext context)
    {
        Guid? stationId = request.HasKitchenStationId && Guid.TryParse(request.KitchenStationId, out var parsedStation)
            ? parsedStation : null;

        return OrderingMapping.Map(await service.GetSummary(
            stationId,
            context.CancellationToken));
    }

    public override async Task<KitchenBatchListReply> GetBatches(KitchenBatchListRequest request, ServerCallContext context)
    {
        Guid? stationId = request.HasKitchenStationId && Guid.TryParse(request.KitchenStationId, out var parsedStation)
            ? parsedStation : null;

        var batches = await service.GetBatches(stationId, context.CancellationToken);
        var reply = new KitchenBatchListReply();

        foreach (var b in batches)
        {
            var group = new KitchenBatchGroupInfo
            {
                ItemId = b.ItemId.ToString(),
                ItemName = b.ItemName,
                KitchenStationId = b.KitchenStationId.ToString(),
                KitchenStationName = b.KitchenStationName,
                TotalQuantity = b.TotalQuantity
            };

            foreach (var t in b.Tasks)
            {
                var itemInfo = new KitchenBatchItemInfo
                {
                    KitchenTaskId = t.KitchenTaskId.ToString(),
                    OrderId = t.OrderId.ToString(),
                    OrderNumber = t.OrderNumber,
                    TableCode = t.TableCode,
                    Quantity = t.Quantity,
                    Priority = t.Priority,
                    QueuedAt = t.QueuedAt.ToString("o")
                };

                if (t.EstimatedMinutes.HasValue && t.EstimatedMinutes.Value > 0)
                {
                    itemInfo.EstimatedMinutes = t.EstimatedMinutes.Value;
                }

                if (t.EstimatedMinutes.HasValue && t.EstimatedMinutes.Value > 0)
                {
                    itemInfo.EstimatedMinutes = t.EstimatedMinutes.Value;
                }

                if (!string.IsNullOrEmpty(t.Note))
                {
                    itemInfo.Note = t.Note;
                }

                group.Tasks.Add(itemInfo);
            }

            reply.Batches.Add(group);
        }

        return reply;
    }

    public override async Task<KitchenBatchActionReply> StartBatch(KitchenBatchActionRequest request, ServerCallContext context)
    {
        var ids = request.TaskIds.Select(Guid.Parse).ToList();
        var (count, status) = await service.StartBatch(ids, context.CancellationToken);
        var reply = new KitchenBatchActionReply
        {
            AffectedCount = count,
            Status = status
        };
        await AppendTakeawayTargetsAsync(reply, ids, count, context.CancellationToken);
        return reply;
    }

    public override async Task<KitchenBatchActionReply> CompleteBatch(KitchenBatchActionRequest request, ServerCallContext context)
    {
        var ids = request.TaskIds.Select(Guid.Parse).ToList();
        var (count, status) = await service.CompleteBatch(ids, context.CancellationToken);
        var reply = new KitchenBatchActionReply
        {
            AffectedCount = count,
            Status = status
        };
        await AppendTakeawayTargetsAsync(reply, ids, count, context.CancellationToken);
        return reply;
    }

    private async Task AppendTakeawayTargetsAsync(
        KitchenBatchActionReply reply,
        IReadOnlyCollection<Guid> ids,
        int affectedCount,
        CancellationToken ct)
    {
        if (db is null || affectedCount <= 0 || ids.Count == 0)
        {
            return;
        }

        var targets = await db.KitchenTasks
            .AsNoTracking()
            .Where(task => ids.Contains(task.KitchenTaskId)
                && task.OrderItem != null
                && task.OrderItem.Order.Channel == "Takeaway"
                && task.OrderItem.Order.CustomerUserRef.HasValue
                && task.OrderItem.Order.RestaurantRef.HasValue)
            .Select(task => new
            {
                task.OrderItem.Order.OrderId,
                RestaurantId = task.OrderItem.Order.RestaurantRef!.Value,
                CustomerUserId = task.OrderItem.Order.CustomerUserRef!.Value,
                task.OrderItem.Order.Status
            })
            .Distinct()
            .ToListAsync(ct);

        foreach (var target in targets)
        {
            reply.TakeawayOrders.Add(new TakeawayOrderTargetInfo
            {
                OrderId = target.OrderId.ToString(),
                RestaurantId = target.RestaurantId.ToString(),
                CustomerUserId = target.CustomerUserId.ToString(),
                Status = target.Status ?? string.Empty
            });
        }
    }

    public override async Task<KitchenTaskInfo> RemakeTask(KitchenTaskRemakeRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.RemakeTask(
            Guid.Parse(request.Id),
            request.Reason,
            context.CancellationToken));
    }

    public override async Task<FireCourseReply> FireCourse(FireCourseRequest request, ServerCallContext context)
    {
        Guid? orderId = request.HasOrderId && Guid.TryParse(request.OrderId, out var parsedOrder)
            ? parsedOrder : null;

        var result = await service.FireCourse(
            Guid.Parse(request.TableSessionId),
            orderId,
            request.Course,
            context.CancellationToken);

        return new FireCourseReply
        {
            ActivatedCount = result.ActivatedCount,
            Message = result.Message
        };
    }
}


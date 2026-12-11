using Backend.Contracts.Inventory;
using Grpc.Core;
using Inventory.BLL.Services;
using Inventory.Common.DTOs;
using Inventory.DAL.Models;

namespace Inventory.API.GrpcServices;

public sealed class StockIssueGrpcService(StockIssueService service) : StockIssueGrpc.StockIssueGrpcBase
{
    public override async Task<StockIssueInfo> Create(StockIssueWriteRequest request, ServerCallContext context)
    {
        var issue = await service.Create(new StockIssueWriteDTO
        {
            StockIssueId = InventoryMapping.Id(request.Id),
            Reason = request.Reason,
            Items = request.Items.Select(line => new StockIssueLineDTO
            {
                IngredientId = InventoryMapping.Id(line.IngredientId),
                Quantity = InventoryMapping.Decimal(line.Quantity),
                GoodsReceiptItemId = line.HasReceiptItemId && !string.IsNullOrWhiteSpace(line.ReceiptItemId)
                    ? InventoryMapping.Id(line.ReceiptItemId)
                    : null,
                IsDisposal = line.HasIsDisposal && line.IsDisposal
            }).ToList()
        }, context.CancellationToken);
        var createdByName = await service.GetCreatorNameAsync(issue, context.CancellationToken);
        return Map(issue, createdByName);
    }

    public override async Task<StockIssueInfo> GetById(InventoryIdRequest request, ServerCallContext context)
    {
        var issue = await service.GetById(InventoryMapping.Id(request.Id), context.CancellationToken);
        var createdByName = await service.GetCreatorNameAsync(issue, context.CancellationToken);
        return Map(issue, createdByName);
    }

    public override async Task<CookingDeductionReply> DeductForCooking(CookingDeductionRequest request, ServerCallContext context)
    {
        var dto = new CookingDeductionDTO
        {
            CookingEventId = InventoryMapping.Id(request.CookingEventId),
            Items = request.Items.Select(item => new CookingItemDeductionDTO
            {
                TaskId = InventoryMapping.Id(item.TaskId),
                OrderItemId = InventoryMapping.Id(item.OrderItemId),
                DishName = item.DishName ?? string.Empty,
                Quantity = item.Quantity,
                Ingredients = item.Ingredients.Select(line => new StockIssueLineDTO
                {
                    IngredientId = InventoryMapping.Id(line.IngredientId),
                    Quantity = InventoryMapping.Decimal(line.Quantity)
                }).ToList()
            }).ToList()
        };

        var result = await service.DeductForCooking(dto, context.CancellationToken);

        var reply = new CookingDeductionReply
        {
            IsSuccess = true,
            StatusCode = 200,
            Message = "Đã trừ nguyên liệu chế biến trong kho thành công.",
            StockIssueId = result.StockIssueId.ToString()
        };

        reply.TaskCosts.AddRange(result.TaskCosts.Select(pair => new CookingTaskCost
        {
            TaskId = pair.Key.ToString(),
            Cost = pair.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
        }));
        reply.Movements.AddRange(result.Movements.Select(InventoryMapping.Map));
        reply.LowStockAlerts.AddRange(result.LowStockAlerts.Select(alert => new LowStockAlert
        {
            IngredientId = alert.IngredientId.ToString(),
            IngredientName = alert.IngredientName,
            CurrentStock = alert.CurrentStock.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture),
            Threshold = alert.Threshold.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)
        }));

        return reply;
    }

    public override async Task<ReturnRestockReply> RestockForReturn(ReturnRestockRequest request, ServerCallContext context)
    {
        var dto = new ReturnRestockDTO
        {
            ReturnEventId = InventoryMapping.Id(request.ReturnEventId),
            Items = request.Items.Select(item => new ReturnRestockItemDTO
            {
                TaskId = InventoryMapping.Id(item.TaskId),
                OrderItemId = InventoryMapping.Id(item.OrderItemId),
                DishName = item.DishName ?? string.Empty,
                OriginalTaskQuantity = item.OriginalTaskQuantity,
                ReturnQuantity = item.ReturnQuantity
            }).ToList()
        };

        var result = await service.RestockForReturn(dto, context.CancellationToken);
        var reply = new ReturnRestockReply
        {
            IsSuccess = true,
            StatusCode = 200,
            Message = result.Restocked
                ? "Đã hoàn nhập kho cho món trả chưa dùng."
                : "Không có bút toán xuất kho chế biến cần hoàn tác.",
            Restocked = result.Restocked,
            StockIssueId = result.StockIssueId == Guid.Empty ? string.Empty : result.StockIssueId.ToString()
        };
        reply.Movements.AddRange(result.Movements.Select(InventoryMapping.Map));
        return reply;
    }

    public override async Task<ReturnReversalReply> ReverseReturn(ReturnReversalRequest request, ServerCallContext context)
    {
        var result = await service.ReverseReturn(InventoryMapping.Id(request.ReturnEventId), context.CancellationToken);
        var reply = new ReturnReversalReply
        {
            IsSuccess = true,
            StatusCode = 200,
            Message = result.Reversed
                ? "Đã hoàn tác bút toán hoàn kho trả món."
                : "Không có bút toán hoàn kho nào cần hoàn tác.",
            Reversed = result.Reversed,
            StockIssueId = result.StockIssueId == Guid.Empty ? string.Empty : result.StockIssueId.ToString()
        };
        reply.Movements.AddRange(result.Movements.Select(InventoryMapping.Map));
        return reply;
    }

    private static StockIssueInfo Map(StockIssue issue, string? createdByName)
    {
        var reply = new StockIssueInfo
        {
            Id = issue.StockIssueId.ToString(),
            CreatedBy = issue.CreatedByRef.ToString(),
            CreatedAt = DateTime.SpecifyKind(issue.CreatedAt, DateTimeKind.Utc).ToString("O"),
            Reason = issue.Reason
        };
        if (!string.IsNullOrWhiteSpace(createdByName))
        {
            reply.CreatedByName = createdByName;
        }

        reply.Allocations.AddRange(issue.Movements.OrderBy(x => x.IngredientId).ThenBy(x => x.GoodsReceiptItemId).Select(InventoryMapping.Map));
        return reply;
    }
}

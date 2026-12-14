using System.Globalization;
using ApiGateway.DTOs.Inventory;
using ApiGateway.Realtime;
using ApiGateway.Swagger;
using Backend.Contracts.Inventory;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Inventory;

[ApiController]
[Route("api/stock-issues")]
[RequireBearerToken]
public sealed class StockIssueController(
    StockIssueGrpc.StockIssueGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    IRestaurantStaffScopeResolver? scopeResolver = null) : InventoryControllerBase
{
    [HttpPost]
    public Task<IActionResult> Create(StockIssueWriteDTO body, CancellationToken ct)
    {
        if (body.Items is null || body.Items.Any(x => x is null))
        {
            return Task.FromResult<IActionResult>(BadRequest(new ResponseDTO("Các dòng phiếu xuất là bắt buộc.", 400)));
        }
        var request = new StockIssueWriteRequest
        {
            Id = body.StockIssueId.ToString(),
            Reason = body.Reason
        };
        request.Items.AddRange(body.Items.Select(line =>
        {
            var item = new StockIssueLine
            {
                IngredientId = line.IngredientId.ToString(),
                Quantity = line.Quantity.ToString(CultureInfo.InvariantCulture)
            };
            if (line.GoodsReceiptItemId.HasValue && line.GoodsReceiptItemId.Value != Guid.Empty)
            {
                item.ReceiptItemId = line.GoodsReceiptItemId.Value.ToString();
            }
            if (line.IsDisposal)
            {
                item.IsDisposal = true;
            }
            return item;
        }));
        return Execute(async () =>
        {
            var reply = await client.CreateAsync(request, Options(ct));
            await PublishInventoryUpdateAsync(
                staffRealtimePublisher,
                scopeResolver,
                "stock_issued",
                ct,
                stockIssueId: CashierRealtimeExtensions.ParseGuidOrNull(reply.Id));
            return Map(reply);
        }, ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async () => Map(await client.GetByIdAsync(new InventoryIdRequest
        {
            Id = id.ToString()
        }, Options(ct))), ct);
    }

    private static object Map(StockIssueInfo issue)
    {
        return new
        {
            StockIssueId = issue.Id,
            CreatedByRef = issue.CreatedBy,
            CreatedByName = issue.HasCreatedByName && !string.IsNullOrWhiteSpace(issue.CreatedByName)
                ? issue.CreatedByName
                : null,
            issue.CreatedAt,
            issue.Reason,
            Allocations = issue.Allocations.Select(MapAllocation).ToList()
        };
    }

    private static object MapAllocation(MovementInfo value)
    {
        return new
        {
            StockMovementId = value.Id,
            StockIssueId = string.IsNullOrEmpty(value.StockIssueId) ? null : value.StockIssueId,
            value.IngredientId,
            GoodsReceiptItemId = string.IsNullOrEmpty(value.ReceiptItemId) ? null : value.ReceiptItemId,
            ReceivedAt = value.HasReceivedAt && !string.IsNullOrEmpty(value.ReceivedAt) ? value.ReceivedAt : null,
            ExpiryDate = value.HasExpiryDate && !string.IsNullOrEmpty(value.ExpiryDate) ? value.ExpiryDate : null,
            value.MovementType,
            QuantityChange = decimal.Parse(value.QuantityChange, CultureInfo.InvariantCulture),
            PerformedByRef = value.PerformedBy,
            value.Reason,
            value.CreatedAt
        };
    }
}

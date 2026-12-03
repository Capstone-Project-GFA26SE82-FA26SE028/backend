using System.Globalization;
using ApiGateway.DTOs.Inventory;
using ApiGateway.Realtime;
using ApiGateway.Swagger;
using Backend.Contracts.Inventory;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Inventory;

[ApiController]
[Route("api/goods-receipts")]
[RequireBearerToken]
public sealed class GoodsReceiptController(
    GoodsReceiptGrpc.GoodsReceiptGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    IRestaurantStaffScopeResolver? scopeResolver = null) : InventoryControllerBase
{
    [HttpPost]
    [EndpointDescription("Mỗi dòng gửi purchaseAmount (tổng tiền) hoặc purchaseUnitPrice (đơn giá theo đơn vị nhập).")]
    public Task<IActionResult> Create(ReceiptWriteDTO body, CancellationToken ct)
    {
        if (body.Items is null || body.Items.Any(x => x is null || x.ExpiryDate is null))
        {
            return Task.FromResult<IActionResult>(BadRequest(new ResponseDTO("Các dòng phiếu nhập và hạn sử dụng là bắt buộc.", 400)));
        }
        var request = new ReceiptWriteRequest
        {
            Id = body.GoodsReceiptId.ToString(),
            Note = body.Note ?? ""
        };
        foreach (var line in body.Items)
        {
            var item = new ReceiptLine
            {
                UnitId = line.UnitId?.ToString() ?? "",
                IngredientId = line.IngredientId.ToString(),
                ReceivedQuantity = line.ReceivedQuantity.ToString(CultureInfo.InvariantCulture),
                ExpiryDate = line.ExpiryDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            };
            if (line.PurchaseUnitPrice.HasValue)
            {
                item.PurchaseUnitPrice = line.PurchaseUnitPrice.Value.ToString(CultureInfo.InvariantCulture);
            }

            if (line.PurchaseAmount.HasValue)
            {
                item.PurchaseAmount = line.PurchaseAmount.Value.ToString(CultureInfo.InvariantCulture);
            }

            request.Items.Add(item);
        }
        return Execute(async () =>
        {
            var reply = await client.CreateAsync(request, Options(ct));
            await PublishInventoryUpdateAsync(
                staffRealtimePublisher,
                scopeResolver,
                "receipt_created",
                ct,
                goodsReceiptId: CashierRealtimeExtensions.ParseGuidOrNull(reply.Id));
            return InventoryMapping.Map(reply);
        }, ct);
    }

    [HttpPost("{id:guid}/confirm")]
    public Task<IActionResult> Confirm(Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.ConfirmAsync(new InventoryIdRequest
            {
                Id = id.ToString()
            }, Options(ct));
            await PublishInventoryUpdateAsync(
                staffRealtimePublisher,
                scopeResolver,
                "receipt_confirmed",
                ct,
                goodsReceiptId: id);
            return InventoryMapping.Map(reply);
        }, ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async () => InventoryMapping.Map(await client.GetByIdAsync(new InventoryIdRequest
        {
            Id = id.ToString()
        }, Options(ct))), ct);
    }

    [HttpGet]
    public Task<IActionResult> GetAll(CancellationToken ct, int page = 1, int pageSize = 20)
    {
        return Execute(async () =>
        {
            var reply = await client.GetAllAsync(new InventoryPageRequest
            {
                Page = page,
                PageSize = pageSize
            }, Options(ct));
            return new
            {
                Items = reply.Items.Select(InventoryMapping.Map).ToList(),
                reply.TotalCount,
                reply.Page,
                reply.PageSize
            };
        }, ct);
    }
}

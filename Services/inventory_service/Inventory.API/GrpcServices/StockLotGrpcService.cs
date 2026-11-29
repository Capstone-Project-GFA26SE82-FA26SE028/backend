using System.Globalization;
using Backend.Contracts.Inventory;
using Grpc.Core;
using Inventory.BLL.Services;

namespace Inventory.API.GrpcServices;

public sealed class StockLotGrpcService(StockLotService service) : StockLotGrpc.StockLotGrpcBase
{
    public override async Task<StockCostBasisReply> GetCostBasis(StockCostBasisRequest request, ServerCallContext context)
    {
        var values = await service.GetCostBasis(request.IngredientIds.Select(InventoryMapping.Id).ToArray(), context.CancellationToken);
        var reply = new StockCostBasisReply();
        foreach (var value in values)
        {
            var item = new StockCostBasisInfo
            {
                IngredientId = value.IngredientId.ToString(),
                RemainingQuantity = value.RemainingQuantity.ToString(CultureInfo.InvariantCulture)
            };
            if (value.WeightedUnitCost.HasValue)
            {
                item.WeightedUnitCost = value.WeightedUnitCost.Value.ToString(CultureInfo.InvariantCulture);
            }

            reply.Items.Add(item);
        }

        return reply;
    }

    public override async Task<StockLotPage> GetAll(MovementListRequest request, ServerCallContext context)
    {
        var page = await service.GetAll(InventoryMapping.Id(request.IngredientId), request.Page, request.PageSize, context.CancellationToken);
        var reply = new StockLotPage
        {
            TotalCount = page.TotalCount,
            Page = page.Page,
            PageSize = page.PageSize
        };
        reply.Items.AddRange(page.Items.Select(lot => new StockLotInfo
        {
            ReceiptItemId = lot.GoodsReceiptItemId.ToString(),
            ReceiptCode = lot.ReceiptCode ?? "",
            LotCode = $"LOT-{lot.GoodsReceiptItemId.ToString("N")[^12..].ToUpperInvariant()}",
            IngredientId = lot.IngredientId.ToString(),
            ReceivedAt = DateTime.SpecifyKind(lot.ReceivedAt, DateTimeKind.Utc).ToString("O"),
            ExpiryDate = lot.ExpiryDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            ReceivedQuantity = lot.ReceivedQuantity.ToString(CultureInfo.InvariantCulture),
            RemainingQuantity = lot.RemainingQuantity.ToString(CultureInfo.InvariantCulture),
            ExpiryStatus = lot.ExpiryStatus,
            CanIssue = lot.CanIssue
        }));
        return reply;
    }
}

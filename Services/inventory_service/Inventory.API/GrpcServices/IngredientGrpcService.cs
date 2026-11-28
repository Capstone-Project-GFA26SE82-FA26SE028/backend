using Backend.Contracts.Inventory;
using Grpc.Core;
using Inventory.BLL.Services;
using Inventory.Common.DTOs;

namespace Inventory.API.GrpcServices;

public sealed class IngredientGrpcService(IngredientService service) : IngredientGrpc.IngredientGrpcBase
{
    public override async Task<IngredientInfo> Create(IngredientWriteRequest request, ServerCallContext context)
    {
        var ingredient = await service.Create(Write(request), context.CancellationToken);
        var isLowStock = await service.IsLowStockAsync(ingredient, context.CancellationToken);
        return InventoryMapping.Map(ingredient, isLowStock);
    }

    public override async Task<IngredientInfo> Update(IngredientWriteRequest request, ServerCallContext context)
    {
        var ingredient = await service.Update(InventoryMapping.Id(request.Id), Write(request), context.CancellationToken);
        var isLowStock = await service.IsLowStockAsync(ingredient, context.CancellationToken);
        return InventoryMapping.Map(ingredient, isLowStock);
    }

    public override async Task<IngredientInfo> SetStatus(IngredientStatusRequest request, ServerCallContext context)
    {
        var ingredient = await service.SetStatus(InventoryMapping.Id(request.Id), request.IsActive, context.CancellationToken);
        var isLowStock = await service.IsLowStockAsync(ingredient, context.CancellationToken);
        return InventoryMapping.Map(ingredient, isLowStock);
    }

    public override async Task<IngredientInfo> GetById(InventoryIdRequest request, ServerCallContext context)
    {
        var ingredient = await service.GetById(InventoryMapping.Id(request.Id), context.CancellationToken);
        var isLowStock = await service.IsLowStockAsync(ingredient, context.CancellationToken);
        return InventoryMapping.Map(ingredient, isLowStock);
    }

    public override async Task<IngredientPage> GetAll(IngredientListRequest request, ServerCallContext context)
    {
        var page = await service.GetAll(request.Page, request.PageSize, request.HasSearch ? request.Search : null,
            request.HasIsActive ? request.IsActive : null, request.LowStockOnly, context.CancellationToken);
        var reply = new IngredientPage
        {
            TotalCount = page.TotalCount,
            Page = page.Page,
            PageSize = page.PageSize
        };
        reply.Items.AddRange(page.Items.Select(InventoryMapping.Map));
        return reply;
    }

    public override async Task<RecipeReferenceReply> GetRecipeReferences(RecipeReferenceRequest request, ServerCallContext context)
    {
        var references = await service.GetRecipeReferences(
            request.IngredientIds.Select(InventoryMapping.Id).ToArray(),
            request.UnitIds.Select(InventoryMapping.Id).ToArray(), context.CancellationToken);
        var reply = new RecipeReferenceReply();
        reply.Ingredients.AddRange(references.Ingredients.Select(ingredient => new IngredientReferenceInfo
        {
            Id = ingredient.IngredientId.ToString(),
            Code = ingredient.IngredientCode,
            Name = ingredient.IngredientName
        }));
        reply.Units.AddRange(references.Units.Select(unit => new UnitInfo
        {
            Id = unit.UnitId.ToString(),
            Code = unit.Code,
            Name = unit.Name
        }));
        return reply;
    }

    private static IngredientWriteDTO Write(IngredientWriteRequest request)
    {
        return new IngredientWriteDTO
        {
            IngredientName = request.Name,
            BaseUnit = request.BaseUnit,
            LowStockThreshold = InventoryMapping.Decimal(request.LowStockThreshold)
        };
    }
}

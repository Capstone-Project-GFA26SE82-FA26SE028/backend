using System.Globalization;
using ApiGateway.DTOs.Catalog;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Catalog;
using Backend.Contracts.Inventory;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.CatalogController;

[ApiController]
[RequireBearerToken]
public sealed class RecipeController(
    RecipeGrpc.RecipeGrpcClient client,
    IngredientGrpc.IngredientGrpcClient inventory,
    StockLotGrpc.StockLotGrpcClient stockLots,
    IOptions<CatalogClientSettings> settings,
    IMenuRealtimePublisher? menuRealtimePublisher = null,
    IKitchenRealtimePublisher? kitchenRealtimePublisher = null,
    IRestaurantStaffScopeResolver? scopeResolver = null) : CatalogControllerBase(settings)
{
    [HttpPost("api/items/{itemId:guid}/recipes")]
    public Task<IActionResult> Create(
        Guid itemId,
        CreateRecipeVersionDTO body,
        CancellationToken cancellationToken)
    {
        return Execute(async () =>
        {
            var request = new CreateItemRecipeRequest
            {
                ItemId = itemId.ToString()
            };

            if (body.EffectiveFrom.HasValue)
            {
                request.EffectiveFrom = body.EffectiveFrom.Value.ToString("o", CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrWhiteSpace(body.Instructions))
            {
                request.Instructions = body.Instructions;
            }

            if (body.Ingredients is not null)
            {
                foreach (var ingredient in body.Ingredients)
                {
                    var ingReq = new CreateRecipeIngredientRequest
                    {
                        IngredientRef = ingredient.IngredientRef.ToString(),
                        UnitRef = ingredient.UnitRef.ToString(),
                        Quantity = ingredient.Quantity.ToString(CultureInfo.InvariantCulture)
                    };

                    if (ingredient.ConversionFactor.HasValue)
                    {
                        ingReq.ConversionFactor = ingredient.ConversionFactor.Value.ToString(CultureInfo.InvariantCulture);
                    }

                    request.Ingredients.Add(ingReq);
                }
            }

            if (body.Media is not null)
            {
                if (body.Media.Any(media => media is null))
                {
                    return BadRequest(new ResponseDTO("Danh sách media công thức không hợp lệ.", 400));
                }

                foreach (var media in body.Media)
                {
                    request.Media.Add(new CreateRecipeMediaRequest
                    {
                        MediaType = media.MediaType ?? string.Empty,
                        Url = media.Url ?? string.Empty,
                        DisplayOrder = media.DisplayOrder
                    });
                }
            }

            var reply = await client.CreateItemRecipeAsync(request, Options(cancellationToken));

            var result = reply.Result is null ? null : Map(reply.Result);
            var response = new ResponseDTO
            {
                StatusCode = reply.StatusCode,
                Message = reply.Message,
                IsSuccess = reply.IsSuccess,
                Result = result
            };

            if (reply.StatusCode == 201 && result is not null)
            {
                Response.Headers.Location = $"/api/recipes/{Uri.EscapeDataString(result.RecipeVersionId.ToString())}";
            }

            if (reply.IsSuccess)
            {
                await PublishRecipeUpdatedAsync("recipe_updated", cancellationToken, itemId: itemId);
            }

            return StatusCode(reply.StatusCode, response);
        }, cancellationToken);
    }

    [HttpGet("api/items/{itemId:guid}/recipes/active")]
    public Task<IActionResult> GetActive(
        Guid itemId,
        [FromQuery] DateTime? at,
        CancellationToken cancellationToken)
    {
        return Execute(async () =>
        {
            var request = new ActiveItemRecipeRequest
            {
                ItemId = itemId.ToString()
            };

            if (at.HasValue)
            {
                request.At = at.Value.ToString("o", CultureInfo.InvariantCulture);
            }

            var reply = await client.GetActiveItemRecipeAsync(request, Options(cancellationToken));

            return StatusCode(reply.StatusCode, new ResponseDTO
            {
                StatusCode = reply.StatusCode,
                Message = reply.Message,
                IsSuccess = reply.IsSuccess,
                Result = await ReadRecipe(reply.Result, cancellationToken)
            });
        }, cancellationToken);
    }

    [HttpGet("api/items/{itemId:guid}/recipes/active/estimated-cost")]
    public Task<IActionResult> GetEstimatedCost(Guid itemId, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetActiveItemRecipeAsync(new ActiveItemRecipeRequest
            {
                ItemId = itemId.ToString()
            }, Options(ct));
            return await EstimateCost(reply, ct);
        }, ct);
    }

    [HttpGet("api/options/{optionId:guid}/recipes/active/estimated-cost")]
    public Task<IActionResult> GetEstimatedOptionCost(Guid optionId, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetActiveOptionRecipeAsync(new ActiveOptionRecipeRequest
            {
                OptionId = optionId.ToString()
            }, Options(ct));
            return await EstimateCost(reply, ct);
        }, ct);
    }

    private async Task<IActionResult> EstimateCost(RecipeReply reply, CancellationToken ct)
    {
        var response = new ResponseDTO(reply.Message, reply.StatusCode);
        response.IsSuccess = reply.IsSuccess;
        if (!reply.IsSuccess || reply.Result is null)
        {
            return StatusCode(reply.StatusCode, response);
        }

        var recipe = Map(reply.Result);
        var basis = new Dictionary<Guid, StockCostBasisInfo>();
        var options = Options(ct);
        foreach (var ids in recipe.Ingredients.Select(line => line.IngredientRef).Where(id => id != Guid.Empty).Distinct().Chunk(100))
        {
            var request = new StockCostBasisRequest();
            request.IngredientIds.AddRange(ids.Select(id => id.ToString()));
            var stock = await stockLots.GetCostBasisAsync(request, options);
            foreach (var item in stock.Items)
            {
                basis.Add(Guid.Parse(item.IngredientId), item);
            }
        }

        var lines = recipe.Ingredients.Select(line =>
        {
            var stock = basis.GetValueOrDefault(line.IngredientRef);
            decimal? unitCost = stock?.HasWeightedUnitCost == true
                ? decimal.Parse(stock.WeightedUnitCost, CultureInfo.InvariantCulture)
                : null;
            return new
            {
                line.IngredientRef,
                BaseQuantity = line.BaseQuantitySnapshot,
                AvailableBaseQuantity = stock is null ? 0m : decimal.Parse(stock.RemainingQuantity, CultureInfo.InvariantCulture),
                WeightedUnitCost = unitCost,
                EstimatedCost = line.BaseQuantitySnapshot > 0 && unitCost >= 0
                    && (line.BaseQuantitySnapshot <= 1 || unitCost <= decimal.MaxValue / line.BaseQuantitySnapshot)
                    ? unitCost * line.BaseQuantitySnapshot : null
            };
        }).ToList();
        var isComplete = lines.Count > 0 && lines.All(line => line.EstimatedCost.HasValue);
        response.Result = new
        {
            recipe.RecipeVersionId,
            Currency = "VND",
            IsComplete = isComplete,
            EstimatedCostPerPortion = isComplete ? decimal.Round(lines.Sum(line => line.EstimatedCost!.Value), 2, MidpointRounding.AwayFromZero) : (decimal?)null,
            Ingredients = lines
        };
        return StatusCode(reply.StatusCode, response);
    }

    [HttpGet("api/items/{itemId:guid}/recipes")]
    public Task<IActionResult> GetHistory(
        Guid itemId,
        CancellationToken cancellationToken)
    {
        return Execute(async () =>
        {
            var request = new ItemRecipeHistoryRequest
            {
                ItemId = itemId.ToString()
            };

            var reply = await client.GetItemRecipeHistoryAsync(request, Options(cancellationToken));

            return StatusCode(reply.StatusCode, new ResponseDTO
            {
                StatusCode = reply.StatusCode,
                Message = reply.Message,
                IsSuccess = reply.IsSuccess,
                Result = await ReadRecipes(reply.Items, cancellationToken)
            });
        }, cancellationToken);
    }

    [HttpPost("api/options/{optionId:guid}/recipes")]
    public Task<IActionResult> CreateForOption(
        Guid optionId,
        CreateRecipeVersionDTO body,
        CancellationToken cancellationToken)
    {
        return Execute(async () =>
        {
            var request = new CreateOptionRecipeRequest
            {
                OptionId = optionId.ToString()
            };

            if (body.EffectiveFrom.HasValue)
            {
                request.EffectiveFrom = body.EffectiveFrom.Value.ToString("o", CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrWhiteSpace(body.Instructions))
            {
                request.Instructions = body.Instructions;
            }

            if (body.Ingredients is not null)
            {
                foreach (var ingredient in body.Ingredients)
                {
                    var ingReq = new CreateRecipeIngredientRequest
                    {
                        IngredientRef = ingredient.IngredientRef.ToString(),
                        UnitRef = ingredient.UnitRef.ToString(),
                        Quantity = ingredient.Quantity.ToString(CultureInfo.InvariantCulture)
                    };

                    if (ingredient.ConversionFactor.HasValue)
                    {
                        ingReq.ConversionFactor = ingredient.ConversionFactor.Value.ToString(CultureInfo.InvariantCulture);
                    }

                    request.Ingredients.Add(ingReq);
                }
            }

            if (body.Media is not null)
            {
                if (body.Media.Any(media => media is null))
                {
                    return BadRequest(new ResponseDTO("Danh sách media công thức không hợp lệ.", 400));
                }

                foreach (var media in body.Media)
                {
                    request.Media.Add(new CreateRecipeMediaRequest
                    {
                        MediaType = media.MediaType ?? string.Empty,
                        Url = media.Url ?? string.Empty,
                        DisplayOrder = media.DisplayOrder
                    });
                }
            }

            var reply = await client.CreateOptionRecipeAsync(request, Options(cancellationToken));

            var result = reply.Result is null ? null : Map(reply.Result);
            var response = new ResponseDTO
            {
                StatusCode = reply.StatusCode,
                Message = reply.Message,
                IsSuccess = reply.IsSuccess,
                Result = result
            };

            if (reply.StatusCode == 201 && result is not null)
            {
                Response.Headers.Location = $"/api/recipes/{Uri.EscapeDataString(result.RecipeVersionId.ToString())}";
            }

            if (reply.IsSuccess)
            {
                await PublishRecipeUpdatedAsync("option_recipe_updated", cancellationToken, optionId: optionId);
            }

            return StatusCode(reply.StatusCode, response);
        }, cancellationToken);
    }

    [HttpGet("api/options/{optionId:guid}/recipes/active")]
    public Task<IActionResult> GetActiveForOption(
        Guid optionId,
        [FromQuery] DateTime? at,
        CancellationToken cancellationToken)
    {
        return Execute(async () =>
        {
            var request = new ActiveOptionRecipeRequest
            {
                OptionId = optionId.ToString()
            };

            if (at.HasValue)
            {
                request.At = at.Value.ToString("o", CultureInfo.InvariantCulture);
            }

            var reply = await client.GetActiveOptionRecipeAsync(request, Options(cancellationToken));

            return StatusCode(reply.StatusCode, new ResponseDTO
            {
                StatusCode = reply.StatusCode,
                Message = reply.Message,
                IsSuccess = reply.IsSuccess,
                Result = await ReadRecipe(reply.Result, cancellationToken)
            });
        }, cancellationToken);
    }

    [HttpGet("api/options/{optionId:guid}/recipes")]
    public Task<IActionResult> GetHistoryForOption(
        Guid optionId,
        CancellationToken cancellationToken)
    {
        return Execute(async () =>
        {
            var request = new OptionRecipeHistoryRequest
            {
                OptionId = optionId.ToString()
            };

            var reply = await client.GetOptionRecipeHistoryAsync(request, Options(cancellationToken));

            return StatusCode(reply.StatusCode, new ResponseDTO
            {
                StatusCode = reply.StatusCode,
                Message = reply.Message,
                IsSuccess = reply.IsSuccess,
                Result = await ReadRecipes(reply.Items, cancellationToken)
            });
        }, cancellationToken);
    }

    [HttpGet("api/recipes/{recipeVersionId:guid}")]
    public Task<IActionResult> GetById(
        Guid recipeVersionId,
        CancellationToken cancellationToken)
    {
        return Execute(async () =>
        {
            var request = new RecipeIdRequest
            {
                RecipeVersionId = recipeVersionId.ToString()
            };

            var reply = await client.GetRecipeByIdAsync(request, Options(cancellationToken));

            return StatusCode(reply.StatusCode, new ResponseDTO
            {
                StatusCode = reply.StatusCode,
                Message = reply.Message,
                IsSuccess = reply.IsSuccess,
                Result = await ReadRecipe(reply.Result, cancellationToken)
            });
        }, cancellationToken);
    }

    private async Task PublishRecipeUpdatedAsync(
        string action,
        CancellationToken ct,
        Guid? itemId = null,
        Guid? optionId = null)
    {
        if (scopeResolver is null || (menuRealtimePublisher is null && kitchenRealtimePublisher is null))
        {
            return;
        }

        var restaurantId = await scopeResolver.ResolveRestaurantIdAsync(HttpContext, ct);
        if (!restaurantId.HasValue || restaurantId.Value == Guid.Empty)
        {
            return;
        }

        if (menuRealtimePublisher is not null)
        {
            await menuRealtimePublisher.PublishMenuUpdatedAsync(new MenuRealtimeEvent
            {
                RestaurantId = restaurantId.Value,
                Action = action,
                ItemId = itemId,
                OptionId = optionId
            }, ct);
        }

        if (kitchenRealtimePublisher is not null)
        {
            await kitchenRealtimePublisher.PublishKitchenUpdatedAsync(new KitchenRealtimeEvent
            {
                RestaurantId = restaurantId.Value,
                Action = action
            }, ct);
        }
    }

    private async Task<RecipeVersionDTO?> ReadRecipe(RecipeInfo? result, CancellationToken ct)
    {
        if (result is null)
        {
            return null;
        }

        return (await ReadRecipes([result], ct))[0];
    }

    private async Task<List<RecipeVersionDTO>> ReadRecipes(IEnumerable<RecipeInfo> results, CancellationToken ct)
    {
        var recipes = results.Select(Map).ToList();
        var lines = recipes.SelectMany(recipe => recipe.Ingredients).ToList();
        var ingredientBatches = lines.Select(line => line.IngredientRef).Where(id => id != Guid.Empty)
            .Distinct().Chunk(100).ToArray();
        var unitBatches = lines.Select(line => line.UnitRef).Where(id => id != Guid.Empty)
            .Distinct().Chunk(100).ToArray();
        var ingredients = new Dictionary<Guid, IngredientReferenceInfo>();
        var units = new Dictionary<Guid, UnitInfo>();
        var options = Options(ct);

        try
        {
            for (var index = 0; index < Math.Max(ingredientBatches.Length, unitBatches.Length); index++)
            {
                var request = new RecipeReferenceRequest();
                request.IngredientIds.AddRange((ingredientBatches.ElementAtOrDefault(index) ?? []).Select(id => id.ToString()));
                request.UnitIds.AddRange((unitBatches.ElementAtOrDefault(index) ?? []).Select(id => id.ToString()));
                var reply = await inventory.GetRecipeReferencesAsync(request, options);
                foreach (var ingredient in reply.Ingredients)
                {
                    if (Guid.TryParse(ingredient.Id, out var id))
                    {
                        ingredients[id] = ingredient;
                    }
                }

                foreach (var unit in reply.Units)
                {
                    if (Guid.TryParse(unit.Id, out var id))
                    {
                        units[id] = unit;
                    }
                }
            }
        }
        catch (RpcException) when (!ct.IsCancellationRequested)
        {
            // Recipe quantities remain available even if reference labels cannot be read.
        }

        foreach (var line in lines)
        {
            if (ingredients.TryGetValue(line.IngredientRef, out var ingredient))
            {
                line.IngredientCode = ingredient.Code;
                line.IngredientName = ingredient.Name;
            }

            if (units.TryGetValue(line.UnitRef, out var unit))
            {
                line.UnitCode = unit.Code;
                line.UnitName = unit.Name;
            }
        }

        return recipes;
    }

    private static RecipeVersionDTO Map(RecipeInfo info)
    {
        var dto = new RecipeVersionDTO
        {
            RecipeVersionId = Guid.TryParse(info.RecipeVersionId, out var rid) ? rid : Guid.Empty,
            ItemId = Guid.TryParse(info.ItemId, out var iid) ? iid : null,
            OptionId = Guid.TryParse(info.OptionId, out var oid) ? oid : null,
            Version = info.Version,
            EffectiveFrom = DateTime.TryParse(info.EffectiveFrom, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var ef) ? ef : DateTime.MinValue,
            EffectiveTo = DateTime.TryParse(info.EffectiveTo, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var et) ? et : null,
            Instructions = info.Instructions
        };

        foreach (var ingredient in info.Ingredients)
        {
            dto.Ingredients.Add(new RecipeIngredientDTO
            {
                RecipeIngredientId = Guid.TryParse(ingredient.RecipeIngredientId, out var riid) ? riid : Guid.Empty,
                RecipeVersionId = Guid.TryParse(ingredient.RecipeVersionId, out var rvid) ? rvid : Guid.Empty,
                IngredientRef = Guid.TryParse(ingredient.IngredientRef, out var ir) ? ir : Guid.Empty,
                UnitRef = Guid.TryParse(ingredient.UnitRef, out var ur) ? ur : Guid.Empty,
                Quantity = decimal.TryParse(ingredient.Quantity, CultureInfo.InvariantCulture, out var q) ? q : 0m,
                BaseQuantitySnapshot = decimal.TryParse(ingredient.BaseQuantitySnapshot, CultureInfo.InvariantCulture, out var bq) ? bq : 0m,
                ConversionFactorSnapshot = decimal.TryParse(ingredient.ConversionFactorSnapshot, CultureInfo.InvariantCulture, out var cf) ? cf : 0m
            });
        }

        foreach (var media in info.Media)
        {
            dto.Media.Add(new RecipeMediaDTO
            {
                RecipeMediaId = Guid.TryParse(media.RecipeMediaId, out var rmid) ? rmid : Guid.Empty,
                RecipeVersionId = Guid.TryParse(media.RecipeVersionId, out var rvm) ? rvm : Guid.Empty,
                MediaType = media.MediaType,
                Url = media.Url,
                DisplayOrder = media.DisplayOrder
            });
        }

        return dto;
    }
}

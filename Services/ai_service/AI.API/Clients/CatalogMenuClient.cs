using System.Globalization;
using AI.API.Diagnostics;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Exceptions;
using AI.Common.Settings;
using Backend.Contracts.Catalog;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace AI.API.Clients;

public sealed class CatalogMenuClient(MenuGrpc.MenuGrpcClient client, IOptions<AISettings> settings, ILogger<CatalogMenuClient> logger) : ICatalogMenuClient
{
    public async Task<MenuPageDTO> GetAllAsync(GuestContext guest, Guid restaurantId, string channel, int page, int pageSize, CancellationToken ct)
    {
        using var timing = new AssistantTiming(logger, "MenuRead");
        var request = new MenuListRequest
        {
            Channel = channel,
            Page = page,
            PageSize = pageSize
        };
        if (guest.IsTakeaway)
        {
            request.RestaurantId = restaurantId.ToString();
        }
        else
        {
            request.Access = Access(guest);
        }

        var reply = await client.GetAllAsync(request, headers: new Metadata
        {
            { "x-restaurant-id", restaurantId.ToString() }
        }, deadline: Deadline(), cancellationToken: ct);
        RequireSuccess(reply.IsSuccess, reply.StatusCode);
        return new MenuPageDTO(reply.Items.Select(item => Map(item, channel)).ToArray(), reply.TotalCount);
    }

    public async Task<MenuItemDTO?> GetByIdAsync(GuestContext guest, Guid restaurantId, string channel, Guid itemId, CancellationToken ct)
    {
        if (guest.IsTakeaway)
        {
            return await FindTakeawayItemAsync(guest, restaurantId, channel, itemId, ct);
        }

        using var timing = new AssistantTiming(logger, "MenuRefresh");
        try
        {
            var reply = await client.GetByIdAsync(new MenuItemRequest
            {
                Access = Access(guest),
                Channel = channel,
                ItemId = itemId.ToString()
            }, headers: new Metadata
            {
                { "x-restaurant-id", restaurantId.ToString() }
            }, deadline: Deadline(), cancellationToken: ct);
            if (reply.StatusCode == 404)
            {
                return null;
            }

            RequireSuccess(reply.IsSuccess, reply.StatusCode);
            if (reply.Result is null)
            {
                throw new AIException(503, "The public menu item response is missing.");
            }

            var item = Map(reply.Result, channel);
            if (item.ItemId != itemId)
            {
                throw new AIException(503, "The public menu returned an unexpected item ID.");
            }

            return item;
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<MenuItemDTO?> FindTakeawayItemAsync(GuestContext guest, Guid restaurantId, string channel, Guid itemId, CancellationToken ct)
    {
        var pageSize = Math.Clamp(settings.Value.MenuPageSize, 1, 100);
        for (var page = 1; page <= 5; page++)
        {
            var result = await GetAllAsync(guest, restaurantId, channel, page, pageSize, ct);
            var found = result.Items.FirstOrDefault(item => item.ItemId == itemId);
            if (found is not null)
            {
                return found;
            }

            if (result.Items.Count == 0 || page * pageSize >= result.TotalCount)
            {
                break;
            }
        }

        return null;
    }

    private DateTime Deadline()
    {
        return DateTime.UtcNow.AddSeconds(settings.Value.DependencyTimeoutSeconds);
    }

    private static void RequireSuccess(bool success, int statusCode)
    {
        if (!success)
        {
            throw new AIException(statusCode is 400 or 401 or 403 ? statusCode : 503, "The public menu could not be retrieved.");
        }
    }

    private static MenuAccessRequest Access(GuestContext guest)
    {
        return new MenuAccessRequest
        {
            TableSessionId = guest.TableSessionId.ToString(),
            GuestToken = guest.Token
        };
    }

    private static MenuItemDTO Map(MenuItemInfo item, string channel)
    {
        if (!Guid.TryParse(item.ItemId, out var id) || id == Guid.Empty
            || !Guid.TryParse(item.CategoryId, out var categoryId) || categoryId == Guid.Empty
            || string.IsNullOrWhiteSpace(item.ItemName) || item.Channel != channel
            || !DateTimeOffset.TryParse(item.EvaluatedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
        {
            throw new AIException(503, "The public menu item data is invalid.");
        }

        decimal? amount = null;
        Guid? priceId = null;
        if (item.HasPrice)
        {
            if (!decimal.TryParse(item.Price, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) || price < 0)
            {
                throw new AIException(503, "The public menu price is invalid.");
            }

            amount = price;
        }

        if (item.HasPriceId)
        {
            if (!Guid.TryParse(item.PriceId, out var parsed) || parsed == Guid.Empty)
            {
                throw new AIException(503, "The public menu price reference is invalid.");
            }

            priceId = parsed;
        }

        if (item.CanOrder && (!amount.HasValue || !priceId.HasValue))
        {
            throw new AIException(503, "An orderable public menu item must have a verified price reference.");
        }

        return new MenuItemDTO
        {
            ItemId = id,
            CategoryId = categoryId,
            CategoryName = item.CategoryName,
            ItemName = item.ItemName,
            Description = item.HasDescription ? item.Description : null,
            ImageUrl = item.HasImageUrl ? item.ImageUrl : null,
            Price = amount,
            PriceId = priceId,
            Availability = item.Availability,
            CanOrder = item.CanOrder,
            UnavailableReason = item.HasUnavailableReason ? item.UnavailableReason : null,
            Channel = channel,
            EvaluatedAt = at,
            RequiresOptionSelection = item.OptionGroups.Any(group => group.MinSelection > 0),
            PreparationTimeMinutes = item.HasPreparationTimeMinutes && item.PreparationTimeMinutes > 0 ? item.PreparationTimeMinutes : null,
            OptionSummary = FormatOptions(item.OptionGroups)
        };
    }

    private static string? FormatOptions(Google.Protobuf.Collections.RepeatedField<MenuOptionGroupInfo> groups)
    {
        if (groups.Count == 0)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var group in groups)
        {
            var selectable = group.Options.Where(option => option.CanSelect && !string.IsNullOrWhiteSpace(option.OptionName)).Take(4).ToArray();
            if (selectable.Length == 0)
            {
                continue;
            }

            var optionsText = string.Join(", ", selectable.Select(option =>
            {
                if (decimal.TryParse(option.ExtraPrice, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var extra) && extra > 0)
                {
                    return $"{option.OptionName.Trim()} (+{extra.ToString("#,0", CultureInfo.GetCultureInfo("vi-VN"))}₫)";
                }

                return option.OptionName.Trim();
            }));

            parts.Add($"{group.OptionGroupName.Trim()}: {optionsText}");
        }

        if (parts.Count == 0)
        {
            return null;
        }

        var summary = string.Join("; ", parts);
        return summary.Length <= 160 ? summary : summary[..160];
    }
}

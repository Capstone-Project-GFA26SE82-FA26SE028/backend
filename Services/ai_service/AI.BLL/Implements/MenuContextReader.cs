using System.Text.RegularExpressions;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Exceptions;
using AI.Common.Settings;
using Microsoft.Extensions.Options;

namespace AI.BLL.Implements;

public sealed class MenuContextReader(ICatalogMenuClient catalog, IOptions<AISettings> options)
{
    public async Task<MenuPageDTO> Read(GuestContext guest, Guid restaurantId, CancellationToken ct)
    {
        var settings = options.Value;
        var channel = ResolveChannel(guest, settings);
        var items = new List<MenuItemDTO>();
        var total = 0;
        for (var page = 1; items.Count < settings.MaximumMenuItems; page++)
        {
            var result = await catalog.GetAllAsync(guest, restaurantId, channel, page, settings.MenuPageSize, ct);
            total = result.TotalCount;
            if (total < 0 || result.Items.Any(item => item.ItemId == Guid.Empty || item.Channel != channel))
            {
                throw new AIException(503, "The public menu response is invalid.");
            }

            items.AddRange(result.Items.Take(settings.MaximumMenuItems - items.Count));
            if (result.Items.Count == 0 || items.Count >= total)
            {
                break;
            }
        }

        return new MenuPageDTO(items.DistinctBy(item => item.ItemId).ToArray(), total);
    }

    public IReadOnlyList<MenuItemDTO> Candidates(IEnumerable<MenuItemDTO> menu, string query, bool requireMatch = false)
    {
        var ignored = new HashSet<string>(StringComparer.Ordinal)
        {
            "cho", "minh", "toi", "ban", "mon", "nao", "gi", "co", "goi", "mot", "gia", "duoi", "nghin", "ngan",
            "the", "and", "for", "please", "what", "can", "order", "some", "suggest", "recommend", "xuat", "voi", "muon", "them"
        };
        var folded = ChatConversation.Fold(query);
        var words = Regex.Matches(folded, @"[\p{L}\p{N}]+")
            .Select(match => match.Value).Where(word => word.Length >= 2 && !ignored.Contains(word)).Distinct().ToList();
        if (words.Any(word => word is "nuoc" or "uong" or "drink" or "drinks" or "beverage"))
        {
            words.AddRange(["do uong", "drink", "beverage"]);
        }

        return menu.Select(item => new
            {
                Item = item,
                Name = ChatConversation.Fold(item.ItemName),
                Category = ChatConversation.Fold(item.CategoryName),
                Description = ChatConversation.Fold(item.Description ?? string.Empty)
            })
            .Select(value => new
            {
                value.Item,
                Score = words.Distinct().Sum(word =>
                    (value.Name.Contains(word, StringComparison.Ordinal) ? 6 : 0)
                    + (value.Category.Contains(word, StringComparison.Ordinal) ? 3 : 0)
                    + (value.Description.Contains(word, StringComparison.Ordinal) ? 2 : 0))
            })
            .Where(value => !requireMatch || value.Score > 0)
            .OrderByDescending(value => value.Score)
            .ThenBy(value => value.Item.ItemId).Take(options.Value.ModelCandidateCount).Select(value => value.Item).ToArray();
    }

    public async Task<MenuItemDTO?> Refresh(GuestContext guest, Guid restaurantId, Guid itemId, CancellationToken ct)
    {
        var channel = ResolveChannel(guest, options.Value);
        var item = await catalog.GetByIdAsync(guest, restaurantId, channel, itemId, ct);
        if (item is not null && (item.ItemId != itemId || item.Channel != channel))
        {
            throw new AIException(503, "The refreshed menu response does not match the requested item.");
        }

        return item;
    }

    private static string ResolveChannel(GuestContext guest, AISettings settings)
    {
        return guest.IsTakeaway ? "Takeaway" : settings.Channel;
    }
}

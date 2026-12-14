using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Exceptions;
using AI.Common.Settings;
using AI.Common.Text;
using Microsoft.Extensions.Options;

namespace AI.BLL.Implements;

public sealed class RecommendationService(
    IGuestAccessClient guests,
    ICartClient carts,
    MenuContextReader menu,
    IAssistantModelClient model,
    IOptions<AISettings> options,
    TimeProvider clock,
    IPopularMenuClient? popularMenu = null,
    ICartRecommendationHistory? recommendationHistory = null) : IRecommendationService
{
    public async Task<RecommendationResponseDTO> Recommend(RecommendationRequestDTO request, CancellationToken ct)
    {
        AssistantRules.ValidateGuest(request.Guest);
        var settings = options.Value;
        if (request.CartId == Guid.Empty || request.Limit < 1 || request.Limit > settings.MaximumSuggestions)
        {
            throw new AIException(400, "A valid cart ID and a recommendation limit within the configured maximum are required.");
        }

        if (request.ExcludeItemIds is not null && request.ExcludeItemIds.Count > 50)
        {
            throw new AIException(400, "Danh sách món loại trừ tối đa 50 mục.");
        }

        if (settings.DuplicatePolicy != "ItemId")
        {
            throw new AIException(503, "Configure the approved ItemId recommendation duplicate policy.");
        }

        var guest = await guests.VerifyAsync(request.Guest, ct);
        var cart = await carts.GetByIdAsync(request.Guest, guest.RestaurantId, request.CartId, ct);
        AssistantRules.ValidateCart(cart, request.CartId, guest, clock.GetUtcNow());
        if (cart.Items.Count == 0)
        {
            return Result(cart, "Bạn hãy thêm món vào giỏ để nhận gợi ý món ăn kèm hoặc đồ uống.", [], false);
        }

        var source = await menu.Read(request.Guest, guest.RestaurantId, ct);
        var excluded = cart.Items.Select(line => line.ItemId).ToHashSet();
        var cartContext = new List<ModelCartLineDTO>();
        foreach (var line in cart.Items)
        {
            var item = source.Items.FirstOrDefault(item => item.ItemId == line.ItemId)
                ?? await menu.Refresh(request.Guest, guest.RestaurantId, line.ItemId, ct);
            if (item is null)
            {
                throw new AIException(409, "Một món trong giỏ không còn trong thực đơn hiện tại. Bạn vui lòng làm mới giỏ.");
            }

            cartContext.Add(new ModelCartLineDTO(item.ItemName, item.CategoryName, line.Quantity));
        }

        var eligible = source.Items.Where(item => AssistantRules.CanRecommend(item) && !excluded.Contains(item.ItemId)).ToArray();
        var insights = popularMenu is not null
            ? await popularMenu.GetMenuInsightsAsync(request.Guest, guest, 10, 30, ct)
            : new PopularMenuContextDTO([], [], guest.CustomerId.HasValue, guest.CustomerName);

        var recentlySuggested = recommendationHistory is not null
            ? recommendationHistory.GetRecentlySuggested(guest.RestaurantId, cart.CartId, cart.Version)
            : [];
        var candidatePool = SelectCandidatePool(eligible, recentlySuggested, request.ExcludeItemIds, request.Limit, out var resetCycle);

        var candidates = MealCourseClassifier.SelectComplementaryCandidates(candidatePool, cartContext, insights, settings.ModelCandidateCount);

        var limited = source.TotalCount > source.Items.Count || eligible.Length > candidates.Count;
        if (candidates.Count == 0)
        {
            return Result(cart, "Chưa có món ăn kèm hoặc đồ uống phù hợp có thể đặt trong phần thực đơn hiện tại.", [], limited);
        }

        var keyed = AssistantRules.Keyed(candidates);
        var modelRequest = BuildModelRequest(cartContext, keyed, candidatePool, insights, request.Limit, settings.NaturalReply);
        var suggestions = await model.RecommendAsync(modelRequest, ct);
        if (suggestions is null || suggestions.Count > request.Limit || suggestions.Any(choice => choice is null
                || string.IsNullOrWhiteSpace(choice.Key) || !keyed.ContainsKey(choice.Key)
                || (!settings.NaturalReply && !RecommendationReasons.Allowed.Contains(choice.Reason, StringComparer.Ordinal))
                || (settings.NaturalReply && !IsSafeNaturalReason(choice.Reason)))
            || suggestions.Select(choice => choice.Key).Distinct(StringComparer.Ordinal).Count() != suggestions.Count)
        {
            throw new AIException(502, "The model returned invalid or duplicate recommendations.");
        }

        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
        var refreshedCart = await carts.GetByIdAsync(request.Guest, guest.RestaurantId, request.CartId, ct);
        AssistantRules.ValidateCart(refreshedCart, request.CartId, guest, clock.GetUtcNow());
        if (refreshedCart.Version != cart.Version || !SameItems(cart.Items, refreshedCart.Items))
        {
            throw new AIException(409, "Giỏ hàng đã thay đổi trong lúc tạo gợi ý. Bạn vui lòng lấy gợi ý mới.");
        }

        var selected = new List<SuggestedItemDTO>();
        foreach (var suggestion in suggestions)
        {
            var item = await menu.Refresh(request.Guest, guest.RestaurantId, keyed[suggestion.Key].ItemId, ct);
            if (item is not null && AssistantRules.CanRecommend(item) && !excluded.Contains(item.ItemId)
                && selected.All(choice => choice.Item.ItemId != item.ItemId))
            {
                var reason = suggestion.Reason.Trim();
                if (settings.NaturalReply
                    && (!VietnameseTextGuard.IsVietnameseText(reason) || RecommendationReasons.Allowed.Contains(reason, StringComparer.Ordinal)))
                {
                    reason = BuildVietnameseCartReason(item, insights);
                }

                selected.Add(new SuggestedItemDTO(item, reason));
            }
        }

        if (selected.Count > 0 && recommendationHistory is not null)
        {
            recommendationHistory.RecordSuggested(
                guest.RestaurantId,
                refreshedCart.CartId,
                refreshedCart.Version,
                selected.Select(choice => choice.Item.ItemId),
                resetCycle);
        }

        return Result(refreshedCart, selected.Count == 0
            ? "Chưa có gợi ý phù hợp có thể đặt. Bạn vui lòng làm mới giỏ để xem lại."
            : "Bạn có thể thêm các món gợi ý vào giỏ. Hãy chọn đủ tùy chọn bắt buộc trước khi thêm.", selected, limited);
    }

    private static IReadOnlyList<MenuItemDTO> SelectCandidatePool(
        IReadOnlyList<MenuItemDTO> eligible,
        IReadOnlyList<Guid> recentlySuggested,
        IReadOnlyList<Guid>? explicitExclusions,
        int limit,
        out bool resetCycle)
    {
        resetCycle = false;
        if (eligible.Count == 0)
        {
            return eligible;
        }

        var softExcluded = new HashSet<Guid>();
        foreach (var id in recentlySuggested)
        {
            if (id != Guid.Empty)
            {
                softExcluded.Add(id);
            }
        }

        if (explicitExclusions is not null)
        {
            foreach (var id in explicitExclusions)
            {
                if (id != Guid.Empty)
                {
                    softExcluded.Add(id);
                }
            }
        }

        if (softExcluded.Count == 0)
        {
            return eligible;
        }

        var fresh = eligible
            .Where(item => !softExcluded.Contains(item.ItemId))
            .ToArray();
        if (fresh.Length > 0)
        {
            return fresh;
        }

        resetCycle = true;
        var lastSource = recentlySuggested.Count > 0
            ? recentlySuggested
            : explicitExclusions ?? [];
        var lastBatch = lastSource
            .Where(id => id != Guid.Empty)
            .TakeLast(limit)
            .ToHashSet();
        if (lastBatch.Count > 0)
        {
            var withoutLastBatch = eligible
                .Where(item => !lastBatch.Contains(item.ItemId))
                .ToArray();
            if (withoutLastBatch.Length > 0)
            {
                return withoutLastBatch;
            }
        }

        return eligible;
    }

    private static RecommendationModelRequestDTO BuildModelRequest(
        IReadOnlyList<ModelCartLineDTO> cartContext,
        IReadOnlyDictionary<string, MenuItemDTO> keyed,
        IReadOnlyList<MenuItemDTO> eligible,
        PopularMenuContextDTO insights,
        int limit,
        bool naturalReply)
    {
        if (!naturalReply)
        {
            return new RecommendationModelRequestDTO(cartContext, AssistantRules.ModelItems(keyed), limit);
        }

        var presentCourses = cartContext
            .Select(line => MealCourseClassifier.Classify(line.Category, line.Name))
            .Where(course => course != MealCourseClassifier.Other)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var availableCourses = eligible
            .Select(item => MealCourseClassifier.Classify(item.CategoryName, item.ItemName))
            .Where(course => course != MealCourseClassifier.Other)
            .ToHashSet(StringComparer.Ordinal);
        var missingCourses = MealCourseClassifier.MissingCourses(presentCourses, availableCourses);

        var popularityById = insights.RestaurantPopular.ToDictionary(entry => entry.ItemId);
        var favoriteById = insights.CustomerFavorites.ToDictionary(entry => entry.ItemId);
        var topPopularIds = insights.RestaurantPopular.Where(entry => entry.TotalQuantity > 0).Take(3).Select(entry => entry.ItemId).ToHashSet();
        var topFavoriteIds = insights.CustomerFavorites.Where(entry => entry.TotalQuantity > 0).Take(3).Select(entry => entry.ItemId).ToHashSet();

        var items = keyed.Select(entry =>
        {
            var item = entry.Value;
            return new ModelItemDTO(
                entry.Key,
                item.ItemName,
                item.CategoryName,
                item.Description,
                item.Price,
                item.CanOrder)
            {
                PreparationTimeMinutes = item.PreparationTimeMinutes,
                OptionSummary = item.OptionSummary,
                OrderedQuantity = popularityById.TryGetValue(item.ItemId, out var pop) ? pop.TotalQuantity : 0,
                IsTopOrdered = topPopularIds.Contains(item.ItemId),
                CustomerOrderedQuantity = favoriteById.TryGetValue(item.ItemId, out var fav) ? fav.TotalQuantity : 0,
                IsCustomerFavorite = topFavoriteIds.Contains(item.ItemId)
            };
        }).ToArray();

        var itemById = eligible.ToDictionary(item => item.ItemId);
        var customerFavorites = insights.CustomerFavorites
            .Where(entry => entry.TotalQuantity > 0 && itemById.ContainsKey(entry.ItemId))
            .Take(5)
            .Select(entry => $"{itemById[entry.ItemId].ItemName} ({entry.TotalQuantity} phần)")
            .ToArray();
        var topOrdered = insights.RestaurantPopular
            .Where(entry => entry.TotalQuantity > 0 && itemById.ContainsKey(entry.ItemId))
            .Take(5)
            .Select(entry => $"{itemById[entry.ItemId].ItemName} ({entry.TotalQuantity} phần)")
            .ToArray();

        return new RecommendationModelRequestDTO(cartContext, items, limit)
        {
            PresentCourses = presentCourses,
            MissingCourses = missingCourses,
            CustomerFavorites = customerFavorites,
            TopOrdered = topOrdered
        };
    }

    private static bool IsSafeNaturalReason(string? reason)
    {
        return !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= 160;
    }

    private static string BuildVietnameseCartReason(MenuItemDTO item, PopularMenuContextDTO insights)
    {
        if (insights.CustomerFavorites.Any(entry => entry.ItemId == item.ItemId && entry.TotalQuantity > 0))
        {
            return "Món tủ bạn từng gọi nhiều, rất hợp để thêm vào đơn lần này.";
        }

        if (insights.RestaurantPopular.Any(entry => entry.ItemId == item.ItemId && entry.TotalQuantity > 0))
        {
            return "Món bán chạy của nhà hàng, kết hợp hài hòa với các món trong giỏ.";
        }

        var course = MealCourseClassifier.Classify(item.CategoryName, item.ItemName);
        return course switch
        {
            MealCourseClassifier.Main => "Món chính đậm đà giúp bữa ăn thêm no tròn vị.",
            MealCourseClassifier.Drink => "Đồ uống thanh mát rất hợp dùng kèm bữa ăn của bạn.",
            MealCourseClassifier.Dessert => "Món tráng miệng nhẹ nhàng cân bằng vị sau bữa chính.",
            MealCourseClassifier.Starter => "Món ăn kèm khai vị hợp gọi thêm để đa dạng hương vị.",
            _ => RecommendationReasons.Allowed[0]
        };
    }

    private static bool SameItems(IReadOnlyList<CartLineDTO> first, IReadOnlyList<CartLineDTO> second)
    {
        return first.OrderBy(line => line.ItemId).ThenBy(line => line.Quantity)
            .SequenceEqual(second.OrderBy(line => line.ItemId).ThenBy(line => line.Quantity));
    }

    public async Task<MenuRecommendationResponseDTO> RecommendMenu(MenuRecommendationRequestDTO request, CancellationToken ct)
    {
        AssistantRules.ValidateGuest(request.Guest);
        var limit = request.Limit <= 0 ? 4 : request.Limit;
        if (limit > 6)
        {
            throw new AIException(400, "Số lượng món gợi ý thực đơn phải từ 1 đến 6.");
        }

        var guest = await guests.VerifyAsync(request.Guest, ct);
        var source = await menu.Read(request.Guest, guest.RestaurantId, ct);
        var orderable = source.Items.Where(AssistantRules.CanRecommend).ToArray();
        var mealPeriod = ResolveMealPeriod(clock.GetUtcNow());

        var insights = popularMenu is not null
            ? await popularMenu.GetMenuInsightsAsync(request.Guest, guest, 12, 30, ct)
            : new PopularMenuContextDTO([], [], guest.CustomerId.HasValue, guest.CustomerName);

        var orderableById = orderable.ToDictionary(item => item.ItemId);
        var selected = new List<PersonalizedMenuItemDTO>();
        var usedIds = new HashSet<Guid>();
        var usedCourses = new HashSet<string>(StringComparer.Ordinal);

        // 1. Returning customer favorites first (personalized from real order history)
        var favoriteTarget = Math.Min(2, limit);
        foreach (var fav in insights.CustomerFavorites)
        {
            if (selected.Count >= favoriteTarget)
            {
                break;
            }

            if (fav.TotalQuantity <= 0 || !orderableById.TryGetValue(fav.ItemId, out var item) || !usedIds.Add(item.ItemId))
            {
                continue;
            }

            var reason = fav.OrderCount > 1
                ? $"Món tủ bạn đã gọi {fav.TotalQuantity} phần trong {fav.OrderCount} lần trước."
                : $"Món bạn đã chọn ({fav.TotalQuantity} phần) ở lần ghé trước.";
            selected.Add(new PersonalizedMenuItemDTO(item, reason, "Món tủ của bạn", "customer_favorite", fav.TotalQuantity));
            usedCourses.Add(MealCourseClassifier.Classify(item.CategoryName, item.ItemName));
        }

        var isPersonalized = selected.Count > 0;

        // 2. Restaurant 30-day best sellers (prefer diverse courses so the shelf shows starter/main/drink balance)
        var popularOrderable = insights.RestaurantPopular
            .Where(entry => entry.TotalQuantity > 0 && orderableById.ContainsKey(entry.ItemId) && !usedIds.Contains(entry.ItemId))
            .ToArray();

        foreach (var entry in popularOrderable)
        {
            if (selected.Count >= limit)
            {
                break;
            }

            var item = orderableById[entry.ItemId];
            var course = MealCourseClassifier.Classify(item.CategoryName, item.ItemName);
            if (usedCourses.Contains(course) && popularOrderable.Any(other =>
                    !usedIds.Contains(other.ItemId)
                    && !usedCourses.Contains(MealCourseClassifier.Classify(orderableById[other.ItemId].CategoryName, orderableById[other.ItemId].ItemName))))
            {
                continue;
            }

            usedIds.Add(item.ItemId);
            usedCourses.Add(course);
            var reason = $"Được thực khách gọi {entry.TotalQuantity} phần trong 30 ngày qua.";
            selected.Add(new PersonalizedMenuItemDTO(item, reason, "Bán chạy nhất", "best_seller", entry.TotalQuantity));
        }

        // Fill remaining slots from remaining popular items if needed
        foreach (var entry in popularOrderable)
        {
            if (selected.Count >= limit)
            {
                break;
            }

            if (!usedIds.Add(entry.ItemId))
            {
                continue;
            }

            var item = orderableById[entry.ItemId];
            var reason = $"Được thực khách gọi {entry.TotalQuantity} phần trong 30 ngày qua.";
            selected.Add(new PersonalizedMenuItemDTO(item, reason, "Bán chạy nhất", "best_seller", entry.TotalQuantity));
        }

        // 3. Fallback to diverse orderable menu items matched for current meal period
        foreach (var item in orderable)
        {
            if (selected.Count >= limit)
            {
                break;
            }

            var course = MealCourseClassifier.Classify(item.CategoryName, item.ItemName);
            if (usedCourses.Contains(course) && orderable.Any(other =>
                    !usedIds.Contains(other.ItemId)
                    && !usedCourses.Contains(MealCourseClassifier.Classify(other.CategoryName, other.ItemName))))
            {
                continue;
            }

            if (!usedIds.Add(item.ItemId))
            {
                continue;
            }

            usedCourses.Add(course);
            var reason = $"Lựa chọn phù hợp cho {mealPeriod} tại nhà hàng.";
            selected.Add(new PersonalizedMenuItemDTO(item, reason, $"Gợi ý {mealPeriod}", "meal_period", 0));
        }

        foreach (var item in orderable)
        {
            if (selected.Count >= limit)
            {
                break;
            }

            if (!usedIds.Add(item.ItemId))
            {
                continue;
            }

            var reason = $"Lựa chọn phù hợp cho {mealPeriod} tại nhà hàng.";
            selected.Add(new PersonalizedMenuItemDTO(item, reason, $"Gợi ý {mealPeriod}", "meal_period", 0));
        }

        var customerName = !string.IsNullOrWhiteSpace(insights.CustomerName)
            ? insights.CustomerName.Trim()
            : guest.CustomerName;

        string headline;
        if (isPersonalized)
        {
            headline = !string.IsNullOrWhiteSpace(customerName)
                ? $"Chào {customerName}! Gợi ý món tủ của bạn và các món bán chạy cho {mealPeriod}"
                : $"Gợi ý riêng dựa trên lịch sử đặt món của bạn cho {mealPeriod}";
        }
        else if (selected.Any(item => item.Source == "best_seller"))
        {
            headline = $"Món bán chạy được yêu thích nhất cho {mealPeriod} hôm nay";
        }
        else
        {
            headline = $"Gợi ý nổi bật cho {mealPeriod} hôm nay";
        }

        return new MenuRecommendationResponseDTO(
            headline,
            mealPeriod,
            isPersonalized,
            customerName,
            selected,
            clock.GetUtcNow());
    }

    private static string ResolveMealPeriod(DateTimeOffset utcNow)
    {
        var localHour = utcNow.ToOffset(TimeSpan.FromHours(7)).Hour;
        return localHour switch
        {
            >= 5 and < 11 => "buổi sáng",
            >= 11 and < 14 => "buổi trưa",
            >= 14 and < 18 => "buổi chiều",
            >= 18 and < 22 => "buổi tối",
            _ => "khuya"
        };
    }

    private RecommendationResponseDTO Result(CartContextDTO cart, string message, IReadOnlyList<SuggestedItemDTO> items, bool limited)
    {
        return new RecommendationResponseDTO(cart.CartId, cart.Version, message, items, limited, clock.GetUtcNow());
    }
}

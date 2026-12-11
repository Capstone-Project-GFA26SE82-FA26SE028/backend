using System.Text.RegularExpressions;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Exceptions;
using AI.Common.Settings;
using Microsoft.Extensions.Options;

namespace AI.BLL.Implements;

public sealed class ChatService(
    IGuestAccessClient guests,
    MenuContextReader menu,
    IAssistantModelClient model,
    IChatContextToken tokens,
    IOptions<AISettings> options,
    TimeProvider clock,
    IPopularMenuClient? popularMenu = null) : IChatService
{
    public async Task<ChatResponseDTO> Chat(ChatRequestDTO request, CancellationToken ct)
    {
        AssistantRules.ValidateGuest(request.Guest);
        Validate(request);

        var guest = await guests.VerifyAsync(request.Guest, ct);
        var state = request.ConversationContext is null ? new ChatContextDTO() : tokens.Read(request.ConversationContext, guest);
        var question = ChatConversation.Fold(request.Message);
        var detectedLanguage = ChatConversation.PreferredLanguage(request.Message);
        var language = detectedLanguage.Length > 0 ? detectedLanguage : state.Language;
        state = state with { Language = language };
        if (options.Value.NaturalReply)
        {
            return await ChatNaturalAsync(request, guest, state, language, detectedLanguage, question, ct);
        }

        var smallTalk = ChatAnswer.SmallTalk(question);
        if (smallTalk is not null && (request.ConversationContext is not null || request.History.Count == 0))
        {
            language = smallTalk[..2];
            state = state with { Language = language };
            var text = smallTalk.EndsWith("thanks", StringComparison.Ordinal)
                ? ChatText.Pick(language, "You're welcome. Ask me if you need another dish or price checked.", "Không có gì nhé. Bạn cần xem món khác hoặc kiểm tra giá thì cứ hỏi mình.")
                : NonMenuReply("greeting", language);
            return Reply(text, [], false, state, guest);
        }

        var foodFacts = ChatConversation.AsksFoodFacts(question);
        var focus = ChatAnswer.Focus(question);
        var itemFacts = ChatConversation.AsksItemFacts(question) || focus is "description" or "compare";
        if (foodFacts && !itemFacts && (request.ConversationContext is not null || request.History.Count == 0))
        {
            state = ChatConversation.Update(state, question, []);
            return Reply(ChatText.MissingFoodFacts(language), [], false, state, guest);
        }

        var source = await menu.Read(request.Guest, guest.RestaurantId, ct);
        if (request.ConversationContext is null)
        {
            state = ChatConversation.FromHistory(request.History, source.Items);
            language = detectedLanguage.Length > 0 ? detectedLanguage : state.Language;
            state = state with { Language = language };
        }

        var named = ChatConversation.NamedItems(question, source.Items);
        var (references, ambiguous) = ChatConversation.References(question, named, state.PresentedItems);
        var excluding = ChatConversation.ExcludesDishes(question);
        state = ChatConversation.Update(state, question, references);
        if (references.Count == 2 && ChatConversation.WantsCheaper(question))
        {
            focus = "compare";
            itemFacts = true;
        }
        if (foodFacts && !itemFacts)
        {
            return Reply(ChatText.MissingFoodFacts(language), [], false, state, guest);
        }

        var referenced = references.Count == 1 ? source.Items.FirstOrDefault(item => item.ItemId == references[0]) : null;
        if (!ambiguous && !foodFacts && !state.HasAllergyConcern && !state.HasDietaryRestriction && referenced is not null
            && ChatPriceQuestion.TryGetLanguage(question, referenced.ItemName, out var directLanguage))
        {
            AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
            state = state with { Language = directLanguage };
            var directItems = await ReadSelected(request, guest, references, state, false, null, ct);
            var searchLimited = source.TotalCount > source.Items.Count;
            return Reply(Answer(directItems, directLanguage, state, false, false, searchLimited), directItems, searchLimited, state, guest);
        }

        if (!ambiguous && !foodFacts && !state.HasAllergyConcern && !state.HasDietaryRestriction
            && (!ChatConversation.WantsSelection(question) || focus == "compare") && !ChatConversation.AsksForAdditionalSuggestions(question)
            && (references.Count == 1 && focus is "description" or "availability" || references.Count == 2 && focus == "compare"))
        {
            AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
            var directItems = await ReadSelected(request, guest, references, state, false, null, ct);
            var searchLimited = source.TotalCount > source.Items.Count;
            return Reply(Answer(directItems, language, state, false, false, searchLimited, focus), directItems, searchLimited, state, guest);
        }

        var candidates = await Candidates(request, guest, source.Items, state, references, ct);
        var keyed = AssistantRules.Keyed(candidates);
        var modelRequest = ModelRequest(request, state, keyed, references);
        var plan = await model.ChatAsync(modelRequest, ct);
        ValidatePlan(plan, keyed);
        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));

        var neutralLanguage = ChatConversation.IsLanguageNeutral(request.Message);
        if (plan.Language == "other" && detectedLanguage.Length == 0 && !neutralLanguage)
        {
            return Reply("This chat supports English and Vietnamese. Please ask in either language.", [], false, state, guest);
        }

        if (detectedLanguage.Length == 0 && !neutralLanguage)
        {
            language = plan.Language;
        }

        state = state with { Language = language };

        var limited = source.TotalCount > candidates.Count;
        if (plan.Intent is "out_of_scope" or "restaurant" or "food_concern" or "greeting")
        {
            return Reply(NonMenuReply(plan.Intent, language), [], limited, state, guest);
        }

        if (ambiguous || plan.Intent == "clarify" && references.Count == 0)
        {
            return Reply(ChatText.Pick(language, "Which dish do you mean? Please give its name or position in my previous list.",
                "Bạn muốn hỏi món nào? Bạn có thể nhắc tên hoặc số thứ tự của món trong câu trả lời trước."), [], limited, state, guest);
        }

        if (excluding && references.Count > 0 && !ChatConversation.AsksForAlternatives(question) && !itemFacts)
        {
            return Reply(ChatText.Pick(language, "I’ll leave that dish out of future suggestions.",
                "Mình sẽ bỏ món đó khỏi các gợi ý tiếp theo."), [], limited, state, guest);
        }

        if (plan.RememberFoodRestriction && !ChatConversation.ClearsDiet(question))
        {
            state = state with { HasDietaryRestriction = true };
        }

        var uncertainFood = foodFacts || plan.NeedsFoodVerification || plan.RememberFoodRestriction || plan.Intent == "food_information";
        var wantsSelection = ChatConversation.WantsSelection(question);
        var wantsCheaper = ChatConversation.WantsCheaper(question);
        var informationRequested = (references.Count > 0 && (itemFacts || !wantsSelection)
                || plan.Intent == "menu" && !wantsSelection) && !(wantsCheaper && wantsSelection);
        var recommend = !informationRequested && (plan.Intent == "recommendation" || ChatConversation.WantsSelection(question));
        if ((uncertainFood && !informationRequested) || (recommend && (state.HasAllergyConcern || state.HasDietaryRestriction)))
        {
            return Reply(ChatText.MissingFoodFacts(language), [], limited, state, guest);
        }

        if (recommend && state.Preference == "none" && plan.Preference != "none"
            && ChatConversation.RequestedPreference(question) is null)
        {
            state = state with { Preference = plan.Preference };
        }

        if (recommend && plan.MaximumPrice is decimal maximum && state.MaximumPrice is null && question.Any(char.IsDigit))
        {
            state = state with { MaximumPrice = maximum };
        }

        decimal? cheaperThan = null;
        if (recommend && wantsCheaper)
        {
            var comparison = references.Count > 0 ? references : state.PresentedItems;
            if (comparison.Count == 1 && comparison[0] != Guid.Empty)
            {
                var prior = await menu.Refresh(request.Guest, guest.RestaurantId, comparison[0], ct);
                cheaperThan = prior?.Price;
            }

            if (cheaperThan is null)
            {
                return Reply(ChatText.Pick(language, "Which dish should I compare prices with?",
                    "Bạn muốn so giá với món nào?"), [], limited, state, guest);
            }
        }

        var ids = SelectItems(plan, keyed, references, state, informationRequested, recommend, cheaperThan);
        if (recommend && ChatConversation.AsksForAlternatives(question) && references.Count == 0)
        {
            ids = ids.Concat(keyed.Values.Where(item => AssistantRules.CanRecommend(item)
                && !ChatConversation.IsExcluded(item, state) && ChatConversation.MatchesPreference(item, state)
                && ChatConversation.WithinBudget(item, state, cheaperThan)).Select(item => item.ItemId)).Distinct().ToArray();
        }

        var selected = await ReadSelected(request, guest, ids, state, recommend, cheaperThan, ct);
        var answer = Answer(selected, language, state, recommend, uncertainFood, limited, focus);
        if (informationRequested && itemFacts && ChatConversation.AsksForAdditionalSuggestions(question)
            && !uncertainFood && !state.HasAllergyConcern && !state.HasDietaryRestriction)
        {
            var suggestionIds = SelectItems(plan, keyed, [], state, false, true, null)
                .Except(selected.Select(item => item.ItemId)).ToArray();
            var suggestions = await ReadSelected(request, guest, suggestionIds, state, true, null, ct);
            var additional = suggestions.Take(Math.Max(0, options.Value.MaximumSuggestions - selected.Count)).ToArray();
            if (additional.Length > 0)
            {
                answer += ChatText.Pick(language, "\nSuggestions:\n", "\nGợi ý thêm:\n")
                    + string.Join("\n", additional.Select(item => ChatText.Item(item, language, null, false)));
                selected.AddRange(additional);
            }
            else
            {
                answer += ChatText.Pick(language, "\nI couldn't find an additional verified match.",
                    "\nMình chưa tìm được món phù hợp để gợi ý thêm.");
            }
        }

        return Reply(answer, selected, limited, state, guest);
    }

    private async Task<ChatResponseDTO> ChatNaturalAsync(
        ChatRequestDTO request,
        VerifiedGuest guest,
        ChatContextDTO state,
        string language,
        string detectedLanguage,
        string question,
        CancellationToken ct)
    {
        var source = await menu.Read(request.Guest, guest.RestaurantId, ct);
        if (request.ConversationContext is null)
        {
            state = ChatConversation.FromHistory(request.History, source.Items);
            language = detectedLanguage.Length > 0 ? detectedLanguage : state.Language;
            state = state with { Language = language };
        }

        var named = ChatConversation.NamedItems(question, source.Items);
        var (references, _) = ChatConversation.References(question, named, state.PresentedItems);
        state = ChatConversation.Update(state, question, references);

        var insights = popularMenu is null
            ? new PopularMenuContextDTO([], [], guest.CustomerId.HasValue, guest.CustomerName)
            : await popularMenu.GetMenuInsightsAsync(request.Guest, guest, 10, 30, ct);

        var candidates = await NaturalCandidates(request, guest, source.Items, state, references, insights, ct);
        var keyed = AssistantRules.Keyed(candidates);
        var modelRequest = NaturalModelRequest(request, state, keyed, references, source.Items, insights);
        var plan = await model.ChatAsync(modelRequest, ct);
        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));

        var neutralLanguage = ChatConversation.IsLanguageNeutral(request.Message);
        if (detectedLanguage.Length == 0 && !neutralLanguage && plan.Language is "vi" or "en")
        {
            language = plan.Language;
        }

        state = state with { Language = language };
        if (plan.RememberFoodRestriction && !ChatConversation.ClearsDiet(question))
        {
            state = state with { HasDietaryRestriction = true };
        }

        if (state.Preference == "none" && plan.Preference is "warm" or "cool" or "light"
            && ChatConversation.RequestedPreference(question) is null)
        {
            state = state with { Preference = plan.Preference };
        }

        if (plan.MaximumPrice is decimal maximum && maximum >= 0 && state.MaximumPrice is null && question.Any(char.IsDigit))
        {
            state = state with { MaximumPrice = maximum };
        }

        var limited = source.TotalCount > candidates.Count;
        var selectedIds = CollectNaturalItemIds(plan, keyed, options.Value.MaximumSuggestions);
        var selected = await ReadNaturalSelectedAsync(request, guest, selectedIds, ct);

        var cleanedReply = CleanNaturalReply(plan.Reply);
        var answer = !string.IsNullOrWhiteSpace(cleanedReply)
            ? cleanedReply
            : Answer(selected, language, state, plan.Intent == "recommendation", plan.NeedsFoodVerification, limited);

        return Reply(answer, selected, limited, state, guest);
    }

    private static string CleanNaturalReply(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return string.Empty;
        }

        var withoutKeys = Regex.Replace(
            reply,
            @"\s*[\(\[]\s*m\d+(?:\s*,\s*m\d+)*\s*[\)\]]",
            string.Empty,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));

        var collapsedSpaces = Regex.Replace(
            withoutKeys,
            @"[ \t]{2,}",
            " ",
            RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));

        return collapsedSpaces.Trim();
    }

    private async Task<IReadOnlyList<MenuItemDTO>> NaturalCandidates(
        ChatRequestDTO request,
        VerifiedGuest guest,
        IReadOnlyList<MenuItemDTO> items,
        ChatContextDTO state,
        IReadOnlyList<Guid> references,
        PopularMenuContextDTO insights,
        CancellationToken ct)
    {
        var menuById = items.ToDictionary(item => item.ItemId);
        var prioritized = new List<MenuItemDTO>();
        var priorityIds = references
            .Concat(insights.CustomerFavorites.Select(entry => entry.ItemId))
            .Concat(insights.RestaurantPopular.Select(entry => entry.ItemId))
            .Concat(state.PresentedItems)
            .Distinct();

        foreach (var id in priorityIds)
        {
            if (id == Guid.Empty || prioritized.Count >= options.Value.ModelCandidateCount)
            {
                continue;
            }

            var item = menuById.GetValueOrDefault(id)
                ?? await menu.Refresh(request.Guest, guest.RestaurantId, id, ct);
            if (item is not null)
            {
                prioritized.Add(item);
            }
        }

        var ranking = menu.Candidates(items, request.Message);
        var eligible = ranking.Where(item => !ChatConversation.IsExcluded(item, state)
            && ChatConversation.MatchesPreference(item, state));
        return prioritized
            .Concat(eligible)
            .Concat(ranking)
            .DistinctBy(item => item.ItemId)
            .Take(options.Value.ModelCandidateCount)
            .ToArray();
    }

    private ChatModelRequestDTO NaturalModelRequest(
        ChatRequestDTO request,
        ChatContextDTO state,
        IReadOnlyDictionary<string, MenuItemDTO> keyed,
        IReadOnlyList<Guid> references,
        IReadOnlyList<MenuItemDTO> allItems,
        PopularMenuContextDTO insights)
    {
        var keysById = keyed.ToDictionary(entry => entry.Value.ItemId, entry => entry.Key);
        var popularityById = insights.RestaurantPopular.ToDictionary(entry => entry.ItemId);
        var favoriteById = insights.CustomerFavorites.ToDictionary(entry => entry.ItemId);
        var topOrderableIds = insights.RestaurantPopular
            .Where(entry => entry.TotalQuantity > 0 && allItems.Any(item => item.ItemId == entry.ItemId && item.CanOrder))
            .Take(3)
            .Select(entry => entry.ItemId)
            .ToHashSet();
        var topFavoriteIds = insights.CustomerFavorites
            .Where(entry => entry.TotalQuantity > 0 && allItems.Any(item => item.ItemId == entry.ItemId && item.CanOrder))
            .Take(3)
            .Select(entry => entry.ItemId)
            .ToHashSet();

        var menuItems = keyed.Select(entry =>
        {
            var item = entry.Value;
            var soldCount = popularityById.TryGetValue(item.ItemId, out var stat) ? stat.TotalQuantity : 0;
            var customerCount = favoriteById.TryGetValue(item.ItemId, out var fav) ? fav.TotalQuantity : 0;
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
                OrderedQuantity = soldCount,
                IsTopOrdered = topOrderableIds.Contains(item.ItemId),
                CustomerOrderedQuantity = customerCount,
                IsCustomerFavorite = topFavoriteIds.Contains(item.ItemId)
            };
        }).ToArray();

        var itemById = allItems.ToDictionary(item => item.ItemId);
        var topOrderedSummary = insights.RestaurantPopular
            .Where(entry => entry.TotalQuantity > 0 && itemById.ContainsKey(entry.ItemId))
            .Take(5)
            .Select(entry =>
            {
                var item = itemById[entry.ItemId];
                return $"{item.ItemName} ({item.CategoryName}, đã được gọi {entry.TotalQuantity} phần trong 30 ngày gần đây)";
            })
            .ToArray();

        var customerFavoriteSummary = insights.CustomerFavorites
            .Where(entry => entry.TotalQuantity > 0 && itemById.ContainsKey(entry.ItemId))
            .Take(5)
            .Select(entry =>
            {
                var item = itemById[entry.ItemId];
                return $"{item.ItemName} ({item.CategoryName}, khách đã đặt {entry.TotalQuantity} phần trong {entry.OrderCount} đơn trước)";
            })
            .ToArray();

        var categories = allItems
            .Where(item => !string.IsNullOrWhiteSpace(item.CategoryName))
            .Select(item => item.CategoryName.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray();

        var history = request.History
            .TakeLast(4)
            .Select(turn => turn with { Content = turn.Content[..Math.Min(300, turn.Content.Length)] })
            .ToArray();

        return new ChatModelRequestDTO(request.Message, history, menuItems)
        {
            PreviousItems = state.PresentedItems.Select(id => keysById.GetValueOrDefault(id)).ToArray(),
            ReferencedItems = references.Where(keysById.ContainsKey).Select(id => keysById[id]).ToArray(),
            ExcludedItems = state.ExcludedItems.Where(keysById.ContainsKey).Select(id => keysById[id]).ToArray(),
            ExcludedTerms = state.ExcludedTerms,
            RequiresLightMeal = state.RequiresLightMeal,
            Preference = state.Preference,
            DefaultLanguage = state.Language,
            MaximumPrice = state.MaximumPrice,
            MealPeriod = ResolveMealPeriod(clock.GetUtcNow()),
            TopOrderedSummary = topOrderedSummary,
            Categories = categories,
            IsCustomerLoggedIn = insights.IsCustomerAuthenticated,
            CustomerName = insights.CustomerName,
            CustomerFavoriteSummary = customerFavoriteSummary
        };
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

    private static IReadOnlyList<Guid> CollectNaturalItemIds(
        ChatPlanDTO plan,
        IReadOnlyDictionary<string, MenuItemDTO> keyed,
        int maximumSuggestions)
    {
        var ids = new List<Guid>();
        if (plan.RecommendationKeys is not null)
        {
            foreach (var key in plan.RecommendationKeys)
            {
                if (!string.IsNullOrWhiteSpace(key)
                    && keyed.TryGetValue(key, out var item)
                    && AssistantRules.CanRecommend(item)
                    && !ids.Contains(item.ItemId))
                {
                    ids.Add(item.ItemId);
                }
            }
        }

        if (plan.InformationKeys is not null)
        {
            foreach (var key in plan.InformationKeys)
            {
                if (!string.IsNullOrWhiteSpace(key)
                    && keyed.TryGetValue(key, out var item)
                    && !ids.Contains(item.ItemId))
                {
                    ids.Add(item.ItemId);
                }
            }
        }

        return ids.Take(maximumSuggestions).ToArray();
    }

    private async Task<List<MenuItemDTO>> ReadNaturalSelectedAsync(
        ChatRequestDTO request,
        VerifiedGuest guest,
        IReadOnlyList<Guid> ids,
        CancellationToken ct)
    {
        var selected = new List<MenuItemDTO>();
        foreach (var id in ids)
        {
            var item = await menu.Refresh(request.Guest, guest.RestaurantId, id, ct);
            if (item is not null)
            {
                selected.Add(item);
            }

            if (selected.Count == options.Value.MaximumSuggestions)
            {
                break;
            }
        }

        return selected;
    }

    private void Validate(ChatRequestDTO request)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > settings.MaximumMessageLength
            || request.History.Count > settings.MaximumHistoryTurns
            || request.History.Any(turn => turn.Role is not ("user" or "assistant")
                || string.IsNullOrWhiteSpace(turn.Content) || turn.Content.Length > settings.MaximumMessageLength)
            || request.ConversationContext is not null && string.IsNullOrWhiteSpace(request.ConversationContext))
        {
            throw new AIException(400, "Provide a message and bounded user/assistant history within the configured limits.");
        }
    }

    private async Task<IReadOnlyList<MenuItemDTO>> Candidates(ChatRequestDTO request, VerifiedGuest guest,
        IReadOnlyList<MenuItemDTO> items, ChatContextDTO state, IReadOnlyList<Guid> references, CancellationToken ct)
    {
        var menuById = items.ToDictionary(item => item.ItemId);
        var prioritized = new List<MenuItemDTO>();
        foreach (var id in references.Concat(state.PresentedItems).Distinct())
        {
            if (id == Guid.Empty || prioritized.Count >= options.Value.ModelCandidateCount)
            {
                continue;
            }

            var item = menuById.GetValueOrDefault(id)
                ?? await menu.Refresh(request.Guest, guest.RestaurantId, id, ct);
            if (item is not null)
            {
                prioritized.Add(item);
            }
        }

        var ranking = menu.Candidates(items, request.Message);
        var eligible = ranking.Where(item => !ChatConversation.IsExcluded(item, state)
            && ChatConversation.MatchesPreference(item, state));
        var described = state.Preference == "none" ? Enumerable.Empty<MenuItemDTO>() : items.Where(item =>
            !ChatConversation.IsExcluded(item, state) && ChatConversation.MatchesPreference(item, state));
        return prioritized.Concat(eligible).Concat(described).Concat(ranking)
            .DistinctBy(item => item.ItemId).Take(options.Value.ModelCandidateCount).ToArray();
    }

    private static ChatModelRequestDTO ModelRequest(ChatRequestDTO request, ChatContextDTO state,
        IReadOnlyDictionary<string, MenuItemDTO> keyed, IReadOnlyList<Guid> references)
    {
        var keysById = keyed.ToDictionary(entry => entry.Value.ItemId, entry => entry.Key);
        return new ChatModelRequestDTO(request.Message,
            request.History.Where(turn => turn.Role == "user").TakeLast(2)
                .Select(turn => turn with { Content = turn.Content[..Math.Min(180, turn.Content.Length)] }).ToArray(),
            AssistantRules.ModelItems(keyed))
        {
            PreviousItems = state.PresentedItems.Select(id => keysById.GetValueOrDefault(id)).ToArray(),
            ReferencedItems = references.Where(keysById.ContainsKey).Select(id => keysById[id]).ToArray(),
            ExcludedItems = state.ExcludedItems.Where(keysById.ContainsKey).Select(id => keysById[id]).ToArray(),
            ExcludedTerms = state.ExcludedTerms,
            RequiresLightMeal = state.RequiresLightMeal,
            Preference = state.Preference,
            DefaultLanguage = state.Language,
            MaximumPrice = state.MaximumPrice
        };
    }

    private void ValidatePlan(ChatPlanDTO plan, IReadOnlyDictionary<string, MenuItemDTO> keyed)
    {
        if (plan is null || plan.Intent is not ("menu" or "recommendation" or "food_information" or "food_concern"
                or "restaurant" or "out_of_scope" or "clarify" or "greeting")
            || plan.Language is not ("en" or "vi" or "other") || plan.Preference is not ("none" or "warm" or "cool" or "light")
            || plan.InformationKeys is null || plan.RecommendationKeys is null || plan.MaximumPrice is < 0
            || plan.InformationKeys.Count > options.Value.MaximumSuggestions || plan.RecommendationKeys.Count > options.Value.MaximumSuggestions
            || plan.InformationKeys.Concat(plan.RecommendationKeys).Any(key => string.IsNullOrWhiteSpace(key) || !keyed.ContainsKey(key))
            || plan.InformationKeys.Distinct().Count() != plan.InformationKeys.Count
            || plan.RecommendationKeys.Distinct().Count() != plan.RecommendationKeys.Count
            || plan.RecommendationKeys.Any(key => !AssistantRules.CanRecommend(keyed[key])))
        {
            throw new AIException(502, "The model returned an invalid menu selection.");
        }
    }

    private static IReadOnlyList<Guid> SelectItems(ChatPlanDTO plan, IReadOnlyDictionary<string, MenuItemDTO> keyed,
        IReadOnlyList<Guid> references, ChatContextDTO state, bool information, bool recommend, decimal? cheaperThan)
    {
        if (information && references.Count > 0)
        {
            return references;
        }

        var keys = recommend ? plan.RecommendationKeys : plan.InformationKeys;
        var ids = keys.Select(key => keyed[key].ItemId);
        if (recommend && (state.Preference != "none" || state.RequiresLightMeal || cheaperThan.HasValue))
        {
            ids = ids.Concat(keyed.Values.Where(item => AssistantRules.CanRecommend(item)
                && ChatConversation.MatchesPreference(item, state)
                && ChatConversation.WithinBudget(item, state, cheaperThan)).Select(item => item.ItemId));
        }

        return ids.Distinct().ToArray();
    }

    private async Task<List<MenuItemDTO>> ReadSelected(ChatRequestDTO request, VerifiedGuest guest, IReadOnlyList<Guid> ids,
        ChatContextDTO state, bool recommend, decimal? cheaperThan, CancellationToken ct)
    {
        var selected = new List<MenuItemDTO>();
        foreach (var id in ids)
        {
            if (recommend && state.ExcludedItems.Contains(id))
            {
                continue;
            }

            var item = await menu.Refresh(request.Guest, guest.RestaurantId, id, ct);
            if (item is null || recommend && (!AssistantRules.CanRecommend(item)
                || !ChatConversation.MatchesPreference(item, state) || ChatConversation.IsExcluded(item, state)
                || !ChatConversation.WithinBudget(item, state, cheaperThan)))
            {
                continue;
            }

            selected.Add(item);
            if (selected.Count == options.Value.MaximumSuggestions)
            {
                break;
            }
        }

        return selected;
    }

    private static string Answer(IReadOnlyList<MenuItemDTO> items, string language, ChatContextDTO state,
        bool recommend, bool foodFacts, bool limited, string focus = "general")
    {
        var answer = items.Count > 0
            ? string.Join("\n", items.Select(item => ChatAnswer.Item(item, language, recommend ? "recommendation" : focus, recommend ? null : state.MaximumPrice, state.StrictPriceLimit)))
            : ChatText.Pick(language, "I couldn't find a verified match in the current menu. You can try a dish name or ask a staff member.",
                "Mình chưa tìm được món phù hợp trong thực đơn hiện tại. Bạn có thể nhắc tên món hoặc hỏi nhân viên.");
        if (focus == "compare" && items.Count > 0)
        {
            var comparison = ChatAnswer.Compare(items, language);
            if (comparison.Length > 0)
            {
                answer += "\n" + comparison;
            }
        }

        if (recommend && items.Count > 0)
        {
            answer = ChatText.Pick(language, "You can consider:\n", "Bạn có thể cân nhắc:\n") + answer;
        }

        if (foodFacts)
        {
            answer += "\n" + ChatText.MissingFoodFacts(language);
        }

        if (limited)
        {
            answer += ChatText.Pick(language, "\nThis search covers a limited selection of the public menu.",
                "\nKết quả này chỉ bao gồm một phần của thực đơn.");
        }

        return answer;
    }

    private static string NonMenuReply(string intent, string language)
    {
        return intent switch
        {
            "food_concern" => ChatText.Pick(language, "If you suspect a problem with your food, stop eating it and contact a staff member for assistance.",
                "Nếu bạn nghi món ăn có vấn đề, hãy ngừng ăn và báo nhân viên để được hỗ trợ."),
            "restaurant" => ChatText.Pick(language, AssistantRules.MissingRestaurantInformation,
                "Mình chưa có thông tin xác nhận về giờ mở cửa, liên hệ hoặc chính sách của nhà hàng. Bạn vui lòng hỏi nhân viên."),
            "greeting" => ChatText.Pick(language, "I can help you find dishes and check prices or availability. What would you like?",
                "Mình có thể giúp bạn tìm món, xem giá hoặc kiểm tra món còn đặt được không. Bạn muốn hỏi gì?"),
            _ => ChatText.Pick(language, "I can help with the public menu, prices and dish availability. For other matters, please ask a staff member.",
                "Mình có thể hỗ trợ về thực đơn, giá và tình trạng món của nhà hàng.")
        };
    }

    private ChatResponseDTO Reply(string answer, IReadOnlyList<MenuItemDTO> items, bool limited,
        ChatContextDTO state, VerifiedGuest guest)
    {
        if (items.Count > 0)
        {
            state = state with { PresentedItems = items.Select(item => item.ItemId).ToArray() };
        }

        return new ChatResponseDTO(answer, items, limited, clock.GetUtcNow(), tokens.Write(state, guest));
    }
}

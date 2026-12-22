using System.Text.RegularExpressions;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Exceptions;
using AI.Common.Settings;
using AI.Common.Text;
using Microsoft.Extensions.Options;

namespace AI.BLL.Implements;

public sealed class ChatService(
    IGuestAccessClient guests,
    MenuContextReader menu,
    IAssistantModelClient model,
    IChatContextToken tokens,
    IOptions<AISettings> options,
    TimeProvider clock,
    IPopularMenuClient? popularMenu = null,
    IRestaurantChatClient? restaurantClient = null) : IChatService
{
    private static readonly Regex NonSpicy = new(@"\b(?:khong cay|not spicy|non[- ]spicy)\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex SpicyRequest = new(
        @"\b(?:(?<!khong )thich (?:an )?cay|(?:goi y|tim|co|chon) mon(?: (?:nao|an))? cay|mon (?:nao|gi) cay|spicy (?:food|dishes|options))\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex SpicyLabel = new(@"\b(?:cay|spicy)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex BeefRequest = new(
        @"\b(?:mon bo (?:nao|gi|ngon)|(?:keu|hoi|muon|chon|tim|goi y) (?:mon )?bo|beef (?:dishes|options))\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex BeefLabel = new(@"\b(?:bò|beef)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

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
        var rankings = ChatPriceQuestion.Rankings(question);
        if ((rankings.HighestPrice || rankings.BestSeller) && !ChatConversation.AsksFoodFacts(question)
            && !ChatConversation.HasPriceFilter(question))
        {
            return await ReplyWithRankings(request, guest, state, rankings, ct);
        }

        var restaurantFact = RestaurantChat.Fact(question);
        if (restaurantFact is "address" or "travel"
            || (restaurantFact is not null && !ChatConversation.WantsSelection(question)))
        {
            var context = await ReadRestaurantContext(guest, ct);
            AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
            var factAnswer = RestaurantChat.Answer(restaurantFact, context, language, question.Contains("utc", StringComparison.Ordinal), Regex.IsMatch(question, @"\b(?:hom nay|today)\b"));
            return Reply(factAnswer, [], false, state, guest);
        }

        if (BeefRequest.IsMatch(question) && !ChatConversation.AsksFoodFacts(question)
            && !ChatConversation.ExcludesDishes(question))
        {
            return await ReplyWithBeefDishes(request, guest, state, question, ct);
        }

        var wantsNonSpicy = NonSpicy.IsMatch(question) && ChatConversation.WantsSelection(question);
        var spiceRequest = wantsNonSpicy ? NonSpicy : SpicyRequest;
        if (spiceRequest.IsMatch(question) && !ChatConversation.AsksFoodFacts(spiceRequest.Replace(question, "")))
        {
            return await ReplyWithSpicePreference(request, guest, state, question, wantsNonSpicy, ct);
        }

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
        var choosesDish = references.Count == 1 && ChatConversation.ChoosesDish(question) && focus == "general";
        if (choosesDish)
        {
            focus = "availability";
        }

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

        if (await ReplyForPosition(request, guest, source, state, references, question, ct) is { } positionReply)
        {
            return positionReply;
        }

        if (await ReplyByCourse(request, guest, source, state, references, question, ct) is { } courseReply)
        {
            return courseReply;
        }

        if (ChatConversation.HasPriceFilter(question) && (references.Count == 0 || ChatConversation.WantsSelection(question))
            || (references.Count == 0 && (state.MinimumPrice.HasValue || state.MaximumPrice.HasValue)
                && (ChatConversation.WantsSelection(question) || ChatConversation.AsksForAlternatives(question))
                && !ChatConversation.WantsCheaper(question)))
        {
            return await ReplyWithPriceMatches(request, guest, source, state, references, question, ct);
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
            && (choosesDish || !ChatConversation.WantsSelection(question) || focus == "compare") && !ChatConversation.AsksForAdditionalSuggestions(question)
            && (references.Count == 1 && focus is "description" or "availability" || references.Count == 2 && focus == "compare"))
        {
            AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
            var directItems = await ReadSelected(request, guest, references, state, false, null, ct);
            var searchLimited = source.TotalCount > source.Items.Count;
            var answerState = choosesDish ? state with { MaximumPrice = null } : state;
            return Reply(Answer(directItems, language, answerState, false, false, searchLimited, focus), directItems, searchLimited, state, guest);
        }

        var candidates = await Candidates(request, guest, source.Items, state, references, ct);
        var keyed = AssistantRules.Keyed(candidates);
        var modelRequest = ModelRequest(request, state, keyed, references) with
        {
            RestaurantContext = await ReadRestaurantContext(guest, ct)
        };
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

        if (recommend && plan.MaximumPrice is decimal maximum && state.MaximumPrice is null
            && ChatConversation.MealPartySize(question) is null && question.Any(char.IsDigit))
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
        var answer = Answer(selected, language, state, recommend, uncertainFood, limited, focus, modelRequest.PartySize);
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
            state = ChatConversation.FromNaturalHistory(request.History, source.Items);
        }
        else if (state.PresentedItems.Count == 0 && request.History.Count > 0)
        {
            var lastPresented = ChatConversation.ExtractPresentedFromLastAssistant(request.History, source.Items);
            if (lastPresented.Count > 0)
            {
                state = state with { PresentedItems = lastPresented };
            }
        }

        // Luôn thống nhất giao tiếp bằng tiếng Việt đầy đủ ở chế độ trợ lý tự nhiên.
        language = "vi";
        state = state with { Language = language };

        var named = ChatConversation.NamedItems(question, source.Items);
        var (references, ambiguous) = ChatConversation.References(question, named, state.PresentedItems);
        var wantsAlternative = ChatConversation.AsksForAlternatives(question)
            && !(ChatConversation.Restores(question) && references.Count > 0);
        var previouslyPresented = state.PresentedItems;
        state = ChatConversation.Update(state, question, references);
        if (wantsAlternative)
        {
            var lastMentioned = ChatConversation.ExtractPresentedFromLastAssistant(request.History, source.Items);
            var excluded = state.ExcludedItems
                .Concat(previouslyPresented)
                .Concat(lastMentioned)
                .Concat(references)
                .Where(id => id != Guid.Empty)
                .Distinct()
                .TakeLast(24)
                .ToArray();
            state = state with { ExcludedItems = excluded };
        }

        if (await ReplyForPosition(request, guest, source, state, references, question, ct) is { } positionReply)
        {
            return positionReply;
        }

        if (await ReplyByCourse(request, guest, source, state, wantsAlternative ? [] : references, question, ct) is { } courseReply)
        {
            return courseReply;
        }

        if (ChatConversation.HasPriceFilter(question)
            || ((references.Count == 0 || wantsAlternative) && (state.MinimumPrice.HasValue || state.MaximumPrice.HasValue)
                && (ChatConversation.WantsSelection(question) || ChatConversation.AsksForAlternatives(question))
                && !ChatConversation.WantsCheaper(question)))
        {
            return await ReplyWithPriceMatches(request, guest, source, state, wantsAlternative ? [] : references, question, ct);
        }

        if (ambiguous && !wantsAlternative)
        {
            AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
            return Reply("Bạn muốn hỏi món nào? Bạn có thể cho mình tên món hoặc vị trí của món trong danh sách vừa rồi.",
                [], source.TotalCount > source.Items.Count, state, guest);
        }

        var activeReferences = wantsAlternative ? Array.Empty<Guid>() : references;
        var focus = ChatAnswer.Focus(question);
        var choosesDish = activeReferences.Count == 1 && ChatConversation.ChoosesDish(question) && focus == "general";
        if (activeReferences.Count == 1 && (focus == "description" || choosesDish)
            && !ChatConversation.AsksFoodFacts(question) && !ChatConversation.AsksForAdditionalSuggestions(question)
            && !state.HasAllergyConcern && !state.HasDietaryRestriction)
        {
            AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
            var matched = await ReadSelected(request, guest, activeReferences, state, false, null, ct);
            var searchLimited = source.TotalCount > source.Items.Count;
            var answerState = choosesDish ? state with { MaximumPrice = null } : state;
            var answerFocus = choosesDish ? "availability" : focus;
            return Reply(Answer(matched, language, answerState, false, false, searchLimited, answerFocus),
                matched, searchLimited, state, guest);
        }

        if (wantsAlternative)
        {
            var remainingOrderable = source.Items
                .Where(item => AssistantRules.CanRecommend(item) && !ChatConversation.IsExcluded(item, state))
                .ToArray();
            if (remainingOrderable.Length == 0)
            {
                var resetState = state with { ExcludedItems = [], PresentedItems = [] };
                return Reply(
                    "Mình đã gợi ý hết các món hiện có trong thực đơn rồi ạ. Bạn có muốn xem lại các món trước đó hoặc chọn theo nhóm món như khai vị, món chính hay đồ uống không?",
                    [],
                    source.TotalCount > source.Items.Count,
                    resetState,
                    guest);
            }
        }

        var insights = popularMenu is null
            ? new PopularMenuContextDTO([], [], guest.CustomerId.HasValue, guest.CustomerName)
            : await popularMenu.GetMenuInsightsAsync(request.Guest, guest, 10, 30, ct);

        var candidates = await NaturalCandidates(request, guest, source.Items, state, activeReferences, insights, wantsAlternative, ct);
        var keyed = AssistantRules.Keyed(candidates);
        var restaurantContext = await ReadRestaurantContext(guest, ct);
        var modelRequest = NaturalModelRequest(request, state, keyed, activeReferences, source.Items, insights, wantsAlternative) with
        {
            RestaurantContext = restaurantContext,
            MealPeriod = ResolveMealPeriod(restaurantContext.LocalNow ?? clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)))
        };
        var plan = await model.ChatAsync(modelRequest, ct);
        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));

        state = state with { Language = "vi" };
        if (plan.Intent == "restaurant")
        {
            return Reply(NonMenuReply("restaurant", state.Language), [], false, state, guest);
        }

        if (plan.RememberFoodRestriction && !ChatConversation.ClearsDiet(question) && ChatConversation.AsksFoodFacts(question))
        {
            state = state with { HasDietaryRestriction = true };
        }

        if (plan.MaximumPrice is decimal maximum && maximum >= 0 && state.MaximumPrice is null
            && modelRequest.PartySize is null && question.Any(char.IsDigit))
        {
            state = state with { MaximumPrice = maximum };
        }

        var limited = source.TotalCount > candidates.Count;
        var selectedIds = CollectNaturalItemIds(plan, keyed, state, wantsAlternative, activeReferences, options.Value.MaximumSuggestions);
        var selectingWithPreference = (state.Preference != "none" || state.RequiresLightMeal)
            && (wantsAlternative || plan.Intent == "recommendation"
                || (activeReferences.Count == 0 && ChatConversation.WantsSelection(question)));
        if (selectingWithPreference)
        {
            if (state.HasAllergyConcern || state.HasDietaryRestriction || ChatConversation.AsksFoodFacts(question))
            {
                return Reply(ChatText.MissingFoodFacts(state.Language), [], limited, state, guest);
            }

            var eligibleIds = selectedIds.Concat(candidates.Select(item => item.ItemId)).Distinct().ToArray();
            var matches = await ReadSelected(request, guest, eligibleIds, state, true, null, ct);
            var preferenceAnswer = matches.Count > 0
                ? Answer(matches, state.Language, state, true, false, limited, partySize: modelRequest.PartySize)
                : "Mình chưa tìm thấy món đang phục vụ có mô tả phù hợp với yêu cầu của bạn.";
            return Reply(preferenceAnswer, matches, limited, state, guest);
        }

        if (ChatConversation.AsksFoodFacts(question) || plan.NeedsFoodVerification)
        {
            return Reply(ChatText.MissingFoodFacts(state.Language), [], limited, state, guest);
        }

        var recommend = wantsAlternative || plan.Intent == "recommendation"
            || (activeReferences.Count == 0 && ChatConversation.WantsSelection(question));
        if (recommend && (state.HasAllergyConcern || state.HasDietaryRestriction))
        {
            return Reply(ChatText.MissingFoodFacts(state.Language), [], limited, state, guest);
        }

        var selected = await ReadSelected(request, guest, selectedIds, state, recommend, null, ct);
        if (wantsAlternative && selected.Count == 0)
        {
            var fallbackIds = SelectFreshAlternativeIds(candidates, state, options.Value.MaximumSuggestions);
            selected = await ReadSelected(request, guest, fallbackIds, state, true, null, ct);
        }

        var answer = selected.Count == 0 && plan.Intent == "greeting"
            ? NonMenuReply("greeting", state.Language)
            : Answer(selected, state.Language, state, recommend, false, limited, focus, modelRequest.PartySize);

        return Reply(answer, selected, limited, state, guest);
    }

    private async Task<ChatResponseDTO> ReplyWithBeefDishes(
        ChatRequestDTO request, VerifiedGuest guest, ChatContextDTO state, string question, CancellationToken ct)
    {
        var source = await menu.Read(request.Guest, guest.RestaurantId, ct);
        if (request.ConversationContext is null)
        {
            var language = state.Language;
            state = ChatConversation.FromHistory(request.History, source.Items) with { Language = language };
        }

        state = ChatConversation.Update(state, question, []);
        var limited = source.TotalCount > source.Items.Count;
        if (state.HasAllergyConcern || state.HasDietaryRestriction)
        {
            return Reply(ChatText.MissingFoodFacts(state.Language), [], limited, state, guest);
        }

        var ids = source.Items.Where(item => AssistantRules.CanRecommend(item) && IsListedBeef(item))
            .Select(item => item.ItemId).ToArray();
        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
        var selected = await ReadSelected(request, guest, ids, state, true, null, ct, IsListedBeef);
        var answer = selected.Count > 0
            ? Answer(selected, state.Language, state, true, false, limited)
            : ChatText.Pick(state.Language,
                "I couldn't find any available beef dishes matching your request in the menu I checked.",
                "Mình chưa tìm thấy món bò đang phục vụ phù hợp với yêu cầu trong thực đơn đã kiểm tra.");
        return Reply(answer, selected, limited, state, guest);
    }

    private static bool IsListedBeef(MenuItemDTO item)
    {
        return BeefLabel.IsMatch(item.ItemName) || BeefLabel.IsMatch(item.Description ?? "");
    }

    private async Task<ChatResponseDTO> ReplyWithSpicePreference(
        ChatRequestDTO request, VerifiedGuest guest, ChatContextDTO state, string question, bool wantsNonSpicy, CancellationToken ct)
    {
        var source = await menu.Read(request.Guest, guest.RestaurantId, ct);
        if (request.ConversationContext is null)
        {
            var language = state.Language;
            state = ChatConversation.FromHistory(request.History, source.Items) with { Language = language };
        }

        state = ChatConversation.Update(state, question, []);
        var limited = source.TotalCount > source.Items.Count;
        if (state.HasAllergyConcern || state.HasDietaryRestriction)
        {
            return Reply(ChatText.MissingFoodFacts(state.Language), [], limited, state, guest);
        }

        var orderable = source.Items.Where(AssistantRules.CanRecommend).ToArray();
        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
        Func<MenuItemDTO, bool> matchesSpice = wantsNonSpicy ? IsListedNonSpicy : IsListedSpicy;
        var matches = await ReadSelected(request, guest, orderable.Where(matchesSpice).Select(item => item.ItemId).ToArray(),
            state, true, null, ct, matchesSpice);
        if (matches.Count > 0)
        {
            return Reply(Answer(matches, state.Language, state, true, false, limited), matches, limited, state, guest);
        }

        var answer = wantsNonSpicy
            ? ChatText.Pick(state.Language,
                "I couldn't verify any available non-spicy dishes in the menu I checked.",
                "Hiện tại mình chưa tìm thấy món đang phục vụ được ghi rõ là không cay trong thực đơn đã kiểm tra.")
            : ChatText.Pick(state.Language,
                "I couldn't verify any available spicy dishes in the menu I checked.",
                "Hiện tại mình chưa tìm thấy món đang phục vụ được ghi rõ là cay trong thực đơn đã kiểm tra.");
        var alternatives = await ReadSelected(request, guest, orderable.Select(item => item.ItemId).ToArray(),
            state, true, null, ct);
        if (alternatives.Count > 0)
        {
            answer += ChatText.Pick(state.Language,
                "\nHere are other dishes. Please check their spice level with staff.\n",
                "\nBạn có thể xem các món khác dưới đây và hỏi nhân viên về độ cay trước khi đặt.\n")
                + Answer(alternatives, state.Language, state, true, false, limited);
        }

        return Reply(answer, alternatives, limited, state, guest);
    }

    private static bool IsListedNonSpicy(MenuItemDTO item)
    {
        return NonSpicy.IsMatch(ChatConversation.Fold(item.ItemName))
            || NonSpicy.IsMatch(ChatConversation.Fold(item.Description ?? ""));
    }

    private static bool IsListedSpicy(MenuItemDTO item)
    {
        return !IsListedNonSpicy(item)
            && (SpicyLabel.IsMatch(item.ItemName) || SpicyLabel.IsMatch(item.Description ?? ""));
    }

    private async Task<ChatResponseDTO?> ReplyForPosition(ChatRequestDTO request, VerifiedGuest guest, MenuPageDTO source,
        ChatContextDTO state, IReadOnlyList<Guid> references, string question, CancellationToken ct)
    {
        if (references.Count != 1 || !ChatConversation.HasDishPosition(question)
            || ChatConversation.AsksForAlternatives(question) || ChatConversation.AsksForAdditionalSuggestions(question)
            || ChatConversation.AsksFoodFacts(question) || ChatConversation.AsksForPhoto(question)
            || ChatConversation.ExcludesDishes(question) || ChatConversation.Restores(question)
            || state.HasAllergyConcern || state.HasDietaryRestriction)
        {
            return null;
        }

        var focus = ChatAnswer.Focus(question);
        if (focus == "compare" || ChatConversation.WantsCheaper(question))
        {
            return null;
        }

        if (focus == "general")
        {
            focus = "availability";
        }

        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
        var selected = await ReadSelected(request, guest, references, state, false, null, ct);
        var limited = source.TotalCount > source.Items.Count;
        var answerState = ChatConversation.ChoosesDish(question) ? state with { MaximumPrice = null } : state;
        var answer = Answer(selected, state.Language, answerState, false, false, limited, focus);
        if (focus != "description" && selected.Count == 1)
        {
            answer += "\n" + ChatAnswer.MenuDescription(selected[0], state.Language);
        }

        return Reply(answer, selected, limited, state, guest);
    }

    private async Task<ChatResponseDTO?> ReplyByCourse(ChatRequestDTO request, VerifiedGuest guest, MenuPageDTO source,
        ChatContextDTO state, IReadOnlyList<Guid> references, string question, CancellationToken ct)
    {
        if (references.Count > 0 || ChatConversation.AsksFoodFacts(question) || ChatConversation.WantsCheaper(question))
        {
            return null;
        }

        var course = ChatConversation.RequestedCourse(question);
        var partySize = ChatConversation.MealPartySize(question);
        if (course is null && partySize is not >= 4)
        {
            return null;
        }

        var limited = source.TotalCount > source.Items.Count;
        if (state.HasAllergyConcern || state.HasDietaryRestriction)
        {
            return Reply(ChatText.MissingFoodFacts(state.Language), [], limited, state, guest);
        }

        bool MatchesCategory(MenuItemDTO item)
        {
            return course is null
                ? MealCourseClassifier.IsSharingDish(item)
                : MealCourseClassifier.IsRequestedCategory(item, course);
        }

        var available = source.Items.Where(item => MatchesCategory(item) && AssistantRules.CanRecommend(item)
            && !ChatConversation.IsExcluded(item, state) && ChatConversation.MatchesPreference(item, state)
            && ChatConversation.WithinBudget(item, state, null)).ToArray();
        if (course is null && available.Length == 0)
        {
            return null;
        }

        var ids = menu.Candidates(available, request.Message).Concat(available).Select(item => item.ItemId).Distinct().ToArray();
        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
        var selected = await ReadSelected(request, guest, ids, state, true, null, ct, MatchesCategory);
        if (selected.Count > 0)
        {
            return Reply(Answer(selected, state.Language, state, true, false, limited, partySize: partySize),
                selected, limited, state, guest);
        }

        if (course is null)
        {
            return null;
        }

        var (label, english) = course switch
        {
            MealCourseClassifier.HotPot => ("món lẩu", "hot pot dishes"),
            MealCourseClassifier.Drink => ("đồ uống", "drinks"),
            _ => ("món tráng miệng", "desserts")
        };
        if (ChatConversation.AsksForAlternatives(question))
        {
            var alternativeAnswer = ChatText.Pick(state.Language,
                $"I couldn't find any other available {english} matching your request.",
                $"Mình chưa tìm thấy {label} nào khác đang phục vụ phù hợp với yêu cầu của bạn.");
            return Reply(alternativeAnswer, [], limited, state, guest);
        }

        var answer = ChatText.Pick(state.Language,
            $"I couldn't verify any available {english} matching your request.",
            $"Mình chưa tìm thấy {label} đang phục vụ phù hợp với yêu cầu của bạn.");
        return Reply(answer, [], limited, state, guest);
    }

    private async Task<ChatResponseDTO> ReplyWithPriceMatches(
        ChatRequestDTO request,
        VerifiedGuest guest,
        MenuPageDTO source,
        ChatContextDTO state,
        IReadOnlyList<Guid> references,
        string question,
        CancellationToken ct)
    {
        var limited = source.TotalCount > source.Items.Count;
        if (ChatConversation.AsksFoodFacts(question) || state.HasAllergyConcern || state.HasDietaryRestriction)
        {
            return Reply(ChatText.MissingFoodFacts(state.Language), [], limited, state, guest);
        }

        if (state.MinimumPrice is null && state.MaximumPrice is null)
        {
            return Reply(ChatText.Pick(state.Language, "Please enter a valid price in VND.",
                "Bạn vui lòng nhập mức giá hợp lệ bằng đồng nhé."), [], limited, state, guest);
        }

        var eligible = source.Items.Where(item => AssistantRules.CanRecommend(item)
            && !ChatConversation.IsExcluded(item, state) && ChatConversation.MatchesPreference(item, state)
            && ChatConversation.WithinBudget(item, state, null)
            && (references.Count == 0 || references.Contains(item.ItemId))).ToArray();
        var ids = menu.Candidates(eligible, request.Message).Concat(eligible)
            .Select(item => item.ItemId).Distinct().ToArray();

        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
        var selected = await ReadSelected(request, guest, ids, state, true, null, ct);
        if (selected.Count > 0)
        {
            return Reply(Answer(selected, state.Language, state, true, false, limited), selected, limited, state, guest);
        }

        var answer = limited
            ? ChatText.Pick(state.Language,
                "I couldn't find any available dishes matching that price in the menu I checked.",
                "Mình chưa tìm thấy món đang phục vụ phù hợp với mức giá này trong phần thực đơn đã kiểm tra.")
            : ChatText.Pick(state.Language,
                "The restaurant currently has no available dishes matching that price.",
                "Hiện tại nhà hàng chưa phục vụ món nào phù hợp với mức giá này.");

        if (state.MinimumPrice is decimal minimum)
        {
            var highest = await ReadHighestPriceAlternative(request, guest,
                source.Items.Where(AssistantRules.CanRecommend).ToArray(), state, ct);
            if (highest is not null)
            {
                if (ChatConversation.WithinBudget(highest, state, null)
                    && (references.Count == 0 || references.Contains(highest.ItemId)))
                {
                    return Reply(Answer([highest], state.Language, state, true, false, limited), [highest], limited, state, guest);
                }

                if (highest.Price < minimum || (state.StrictMinimumPrice && highest.Price == minimum))
                {
                    var suggestion = ChatText.Pick(state.Language,
                        "The restaurant has other dishes. You can try the highest-priced option I found:",
                        "Nhà hàng còn có các món khác. Bạn có thể thử món có giá cao nhất mình tìm được:");
                    answer += "\n" + suggestion + "\n" + ChatAnswer.Item(highest, state.Language, "recommendation", null, false);
                    return Reply(answer, [highest], limited, state, guest);
                }
            }
        }

        return Reply(answer, [], limited, state, guest);
    }

    private async Task<ChatResponseDTO> ReplyWithRankings(ChatRequestDTO request, VerifiedGuest guest,
        ChatContextDTO state, (bool HighestPrice, bool BestSeller) rankings, CancellationToken ct)
    {
        var language = state.Language;
        var answers = new List<string>();
        var items = new List<MenuItemDTO>();
        var limited = false;
        if (rankings.HighestPrice)
        {
            var source = await menu.Read(request.Guest, guest.RestaurantId, ct);
            limited = source.TotalCount > source.Items.Count;
            var highest = await ReadHighestPriceAlternative(request, guest,
                source.Items.Where(AssistantRules.CanRecommend).ToArray(), new ChatContextDTO(), ct);
            if (highest is null)
            {
                answers.Add(ChatText.Pick(language, "I couldn't verify a highest-priced dish that is available to order.",
                    "Mình chưa xác nhận được món có giá cao nhất đang phục vụ."));
            }
            else
            {
                var label = limited
                    ? ChatText.Pick(language, "The highest-priced orderable dish in the menu I checked is", "Món đang phục vụ có giá cao nhất trong phần thực đơn mình đã kiểm tra là")
                    : ChatText.Pick(language, "The highest-priced dish available to order is", "Món đắt nhất đang phục vụ là");
                answers.Add($"{label} {ChatText.ItemLabel(highest.ItemName)} — {ChatText.Money(highest.Price!.Value, language)}.");
                items.Add(highest);
            }
        }

        if (rankings.BestSeller)
        {
            const int days = 30;
            var insights = popularMenu is null ? null
                : await popularMenu.GetMenuInsightsAsync(request.Guest, guest, 1, days, ct);
            var top = insights?.RestaurantPopular.OrderByDescending(entry => entry.TotalQuantity)
                .ThenByDescending(entry => entry.OrderCount).ThenBy(entry => entry.ItemId).FirstOrDefault();
            var item = top is { TotalQuantity: > 0 }
                ? await menu.Refresh(request.Guest, guest.RestaurantId, top.ItemId, ct)
                : null;
            if (item is null)
            {
                answers.Add(ChatText.Pick(language, "I don't have verified data to identify the bestseller over the last 30 days.",
                    "Mình chưa có đủ dữ liệu đã xác nhận để xác định món bán chạy nhất trong 30 ngày qua."));
            }
            else
            {
                var name = ChatText.ItemLabel(item.ItemName);
                var answer = ChatText.Pick(language,
                    $"The bestseller over the last 30 days is {name}, with {top!.TotalQuantity} portions ordered.",
                    $"Món bán chạy nhất trong 30 ngày qua là {name}, với {top!.TotalQuantity} phần được gọi.");
                if (item.Price is decimal price)
                {
                    var amount = ChatText.Money(price, language);
                    answer += ChatText.Pick(language, $" Current listed price: {amount}.", $" Giá hiện tại: {amount}.");
                }

                if (!item.CanOrder)
                {
                    answer += ChatText.Pick(language, " This dish is currently unavailable to order.", " Món này hiện chưa thể đặt.");
                }

                answers.Add(answer);
                items.Add(item);
            }
        }

        AssistantRules.RequireSameGuest(guest, await guests.VerifyAsync(request.Guest, ct));
        return Reply(string.Join("\n", answers), items.DistinctBy(item => item.ItemId).ToArray(), limited, state, guest);
    }

    private async Task<MenuItemDTO?> ReadHighestPriceAlternative(ChatRequestDTO request, VerifiedGuest guest,
        IReadOnlyList<MenuItemDTO> items, ChatContextDTO state, CancellationToken ct)
    {
        MenuItemDTO? highest = null;
        foreach (var batch in items.Where(item => !ChatConversation.IsExcluded(item, state)).Chunk(8))
        {
            var refreshed = await Task.WhenAll(batch.Select(item => menu.Refresh(request.Guest, guest.RestaurantId, item.ItemId, ct)));
            foreach (var item in refreshed)
            {
                if (item is not null && AssistantRules.CanRecommend(item)
                    && !ChatConversation.IsExcluded(item, state) && ChatConversation.MatchesPreference(item, state)
                    && (highest is null || item.Price > highest.Price))
                {
                    highest = item;
                }
            }
        }

        return highest;
    }

    private async Task<IReadOnlyList<MenuItemDTO>> NaturalCandidates(
        ChatRequestDTO request,
        VerifiedGuest guest,
        IReadOnlyList<MenuItemDTO> items,
        ChatContextDTO state,
        IReadOnlyList<Guid> references,
        PopularMenuContextDTO insights,
        bool wantsAlternative,
        CancellationToken ct)
    {
        var menuById = items.ToDictionary(item => item.ItemId);
        var referenceSet = references.ToHashSet();
        var available = items.Where(item => AssistantRules.CanRecommend(item)
            && !ChatConversation.IsExcluded(item, state)).ToArray();
        var preferred = available.Where(item => ChatConversation.MatchesPreference(item, state)).ToArray();
        var relevant = menu.Candidates(preferred, request.Message, requireMatch: true);
        var prioritized = new List<MenuItemDTO>();
        var priorityIds = references
            .Concat(relevant.Select(item => item.ItemId))
            .Concat((state.Preference != "none" || state.RequiresLightMeal)
                ? preferred.Select(item => item.ItemId) : Enumerable.Empty<Guid>())
            .Concat(insights.CustomerFavorites.Select(entry => entry.ItemId))
            .Concat(insights.RestaurantPopular.Select(entry => entry.ItemId))
            .Concat(wantsAlternative ? Array.Empty<Guid>() : state.PresentedItems)
            .Distinct();

        foreach (var id in priorityIds)
        {
            if (id == Guid.Empty || prioritized.Count >= options.Value.ModelCandidateCount)
            {
                continue;
            }

            var item = menuById.GetValueOrDefault(id)
                ?? await menu.Refresh(request.Guest, guest.RestaurantId, id, ct);
            if (item is null)
            {
                continue;
            }

            if (!referenceSet.Contains(item.ItemId) && ChatConversation.IsExcluded(item, state))
            {
                continue;
            }

            if (wantsAlternative && !AssistantRules.CanRecommend(item))
            {
                continue;
            }

            prioritized.Add(item);
        }

        var ranking = menu.Candidates(items, request.Message);
        var nonExcluded = ranking
            .Where(item => referenceSet.Contains(item.ItemId) || !ChatConversation.IsExcluded(item, state))
            .ToArray();
        var eligible = nonExcluded
            .Where(item => (!wantsAlternative || AssistantRules.CanRecommend(item))
                && ChatConversation.MatchesPreference(item, state))
            .ToArray();

        if (wantsAlternative)
        {
            var freshPool = prioritized
                .Concat(eligible)
                .Concat(nonExcluded.Where(AssistantRules.CanRecommend))
                .DistinctBy(item => item.ItemId)
                .ToArray();
            return DiversifyByCourse(freshPool, options.Value.ModelCandidateCount);
        }

        var combined = prioritized
            .Concat(eligible)
            .Concat(nonExcluded)
            .DistinctBy(item => item.ItemId)
            .Take(options.Value.ModelCandidateCount)
            .ToArray();

        if (combined.Length > 0)
        {
            return combined;
        }

        return ranking
            .DistinctBy(item => item.ItemId)
            .Take(options.Value.ModelCandidateCount)
            .ToArray();
    }

    private static IReadOnlyList<MenuItemDTO> DiversifyByCourse(IReadOnlyList<MenuItemDTO> items, int maxCount)
    {
        if (items.Count <= maxCount)
        {
            return items;
        }

        var buckets = items
            .GroupBy(item => MealCourseClassifier.Classify(item.CategoryName, item.ItemName), StringComparer.Ordinal)
            .Select(group => new Queue<MenuItemDTO>(group))
            .ToList();
        var selected = new List<MenuItemDTO>();
        while (selected.Count < maxCount && buckets.Count > 0)
        {
            for (var index = 0; index < buckets.Count && selected.Count < maxCount; index++)
            {
                if (buckets[index].Count > 0)
                {
                    selected.Add(buckets[index].Dequeue());
                }
            }

            buckets.RemoveAll(queue => queue.Count == 0);
        }

        return selected;
    }

    private ChatModelRequestDTO NaturalModelRequest(
        ChatRequestDTO request,
        ChatContextDTO state,
        IReadOnlyDictionary<string, MenuItemDTO> keyed,
        IReadOnlyList<Guid> references,
        IReadOnlyList<MenuItemDTO> allItems,
        PopularMenuContextDTO insights,
        bool wantsAlternative)
    {
        var keysById = keyed.ToDictionary(entry => entry.Value.ItemId, entry => entry.Key);
        var popularityById = insights.RestaurantPopular.ToDictionary(entry => entry.ItemId);
        var favoriteById = insights.CustomerFavorites.ToDictionary(entry => entry.ItemId);
        var itemById = allItems.ToDictionary(item => item.ItemId);

        var topOrderableIds = insights.RestaurantPopular
            .Where(entry => entry.TotalQuantity > 0
                && itemById.TryGetValue(entry.ItemId, out var item)
                && item.CanOrder
                && !ChatConversation.IsExcluded(item, state))
            .Take(3)
            .Select(entry => entry.ItemId)
            .ToHashSet();
        var topFavoriteIds = insights.CustomerFavorites
            .Where(entry => entry.TotalQuantity > 0
                && itemById.TryGetValue(entry.ItemId, out var item)
                && item.CanOrder
                && !ChatConversation.IsExcluded(item, state))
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
                ImageUrl = item.ImageUrl,
                PreparationTimeMinutes = item.PreparationTimeMinutes,
                OptionSummary = item.OptionSummary,
                OrderedQuantity = soldCount,
                IsTopOrdered = topOrderableIds.Contains(item.ItemId),
                CustomerOrderedQuantity = customerCount,
                IsCustomerFavorite = topFavoriteIds.Contains(item.ItemId)
            };
        }).ToArray();

        var topOrderedSummary = insights.RestaurantPopular
            .Where(entry => entry.TotalQuantity > 0
                && itemById.TryGetValue(entry.ItemId, out var item)
                && !ChatConversation.IsExcluded(item, state))
            .Take(5)
            .Select(entry =>
            {
                var item = itemById[entry.ItemId];
                return $"{item.ItemName} ({item.CategoryName}, đã được gọi {entry.TotalQuantity} phần trong 30 ngày gần đây)";
            })
            .ToArray();

        var customerFavoriteSummary = insights.CustomerFavorites
            .Where(entry => entry.TotalQuantity > 0
                && itemById.TryGetValue(entry.ItemId, out var item)
                && !ChatConversation.IsExcluded(item, state))
            .Take(5)
            .Select(entry =>
            {
                var item = itemById[entry.ItemId];
                return $"{item.ItemName} ({item.CategoryName}, khách đã đặt {entry.TotalQuantity} phần trong {entry.OrderCount} đơn trước)";
            })
            .ToArray();

        var excludedDishNames = state.ExcludedItems
            .Where(itemById.ContainsKey)
            .Select(id => itemById[id].ItemName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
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
            PartySize = ChatConversation.MealPartySize(ChatConversation.Fold(request.Message)),
            QuestionGuidance = ChatQuestionExamples.Guidance(request.Message),
            PreviousItems = state.PresentedItems.Select(id => keysById.GetValueOrDefault(id)).ToArray(),
            ReferencedItems = references.Where(keysById.ContainsKey).Select(id => keysById[id]).ToArray(),
            ExcludedItems = state.ExcludedItems.Where(keysById.ContainsKey).Select(id => keysById[id]).ToArray(),
            ExcludedDishNames = excludedDishNames,
            ExcludedTerms = state.ExcludedTerms,
            WantsAlternativeDishes = wantsAlternative,
            RequiresLightMeal = state.RequiresLightMeal,
            Preference = state.Preference,
            DefaultLanguage = "vi",
            MaximumPrice = state.MaximumPrice,
            MinimumPrice = state.MinimumPrice,
            StrictMinimumPrice = state.StrictMinimumPrice,
            StrictMaximumPrice = state.StrictPriceLimit,
            TopOrderedSummary = topOrderedSummary,
            Categories = categories,
            IsCustomerLoggedIn = insights.IsCustomerAuthenticated,
            CustomerName = insights.CustomerName,
            CustomerFavoriteSummary = customerFavoriteSummary
        };
    }

    private async Task<RestaurantChatContextDTO> ReadRestaurantContext(VerifiedGuest guest, CancellationToken ct)
    {
        var profile = restaurantClient is null ? null : await restaurantClient.ReadAsync(guest.RestaurantId, ct);
        return RestaurantChat.Create(clock.GetUtcNow(), profile);
    }

    private static string ResolveMealPeriod(DateTimeOffset local)
    {
        return local.Hour switch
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
        ChatContextDTO state,
        bool wantsAlternative,
        IReadOnlyList<Guid> activeReferences,
        int maximumSuggestions)
    {
        var referenceSet = activeReferences.ToHashSet();
        var ids = new List<Guid>();
        if (plan.RecommendationKeys is not null)
        {
            foreach (var key in plan.RecommendationKeys)
            {
                if (!string.IsNullOrWhiteSpace(key)
                    && keyed.TryGetValue(key, out var item)
                    && AssistantRules.CanRecommend(item)
                    && (referenceSet.Contains(item.ItemId) || !ChatConversation.IsExcluded(item, state))
                    && !ids.Contains(item.ItemId))
                {
                    ids.Add(item.ItemId);
                }
            }
        }

        if (!wantsAlternative && plan.InformationKeys is not null)
        {
            foreach (var key in plan.InformationKeys)
            {
                if (!string.IsNullOrWhiteSpace(key)
                    && keyed.TryGetValue(key, out var item)
                    && (referenceSet.Contains(item.ItemId) || !ChatConversation.IsExcluded(item, state))
                    && !ids.Contains(item.ItemId))
                {
                    ids.Add(item.ItemId);
                }
            }
        }

        return ids.Take(maximumSuggestions).ToArray();
    }

    private static IReadOnlyList<Guid> SelectFreshAlternativeIds(
        IReadOnlyList<MenuItemDTO> candidates,
        ChatContextDTO state,
        int maximumSuggestions)
    {
        var eligible = candidates
            .Where(item => AssistantRules.CanRecommend(item) && !ChatConversation.IsExcluded(item, state))
            .ToArray();
        return DiversifyByCourse(eligible, Math.Min(3, maximumSuggestions))
            .Select(item => item.ItemId)
            .ToArray();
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
            PartySize = ChatConversation.MealPartySize(ChatConversation.Fold(request.Message)),
            QuestionGuidance = ChatQuestionExamples.Guidance(request.Message),
            PreviousItems = state.PresentedItems.Select(id => keysById.GetValueOrDefault(id)).ToArray(),
            ReferencedItems = references.Where(keysById.ContainsKey).Select(id => keysById[id]).ToArray(),
            ExcludedItems = state.ExcludedItems.Where(keysById.ContainsKey).Select(id => keysById[id]).ToArray(),
            ExcludedTerms = state.ExcludedTerms,
            RequiresLightMeal = state.RequiresLightMeal,
            Preference = state.Preference,
            DefaultLanguage = state.Language,
            MaximumPrice = state.MaximumPrice,
            MinimumPrice = state.MinimumPrice,
            StrictMinimumPrice = state.StrictMinimumPrice,
            StrictMaximumPrice = state.StrictPriceLimit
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
        ChatContextDTO state, bool recommend, decimal? cheaperThan, CancellationToken ct, Func<MenuItemDTO, bool>? matches = null)
    {
        var selected = new List<MenuItemDTO>();
        foreach (var id in ids)
        {
            if (recommend && state.ExcludedItems.Contains(id))
            {
                continue;
            }

            var item = await menu.Refresh(request.Guest, guest.RestaurantId, id, ct);
            if (item is null || matches?.Invoke(item) == false || recommend && (!AssistantRules.CanRecommend(item)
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
        bool recommend, bool foodFacts, bool limited, string focus = "general", int? partySize = null)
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
            var introduction = partySize is int size
                ? ChatText.Pick(language, $"For your group of {size}, you can consider:\n", $"Với nhóm {size} người, bạn có thể cân nhắc:\n")
                : ChatText.Pick(language, "You can consider:\n", "Bạn có thể cân nhắc:\n");
            answer = introduction + answer;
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

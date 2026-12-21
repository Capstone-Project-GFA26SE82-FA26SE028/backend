using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AI.Common.DTOs;

namespace AI.BLL.Implements;

internal static class ChatConversation
{
    private const int MaximumExclusions = 24;
    private const int MaximumPriorItems = 3;
    private const string RestoreVietnamese = @"(?:goi y lai|cho lai|co the chon lai)";
    private const string RestoreEnglish = @"(?:include|allow|suggest)(?=\s+[\p{L}\p{N} ]+\s+again\b)";
    private const string UnwantedVietnamese = @"khong muon(?: (?:an|uong|dung))?";

    private static readonly Regex Ordinal = Pattern(@"\b(?:mon (?:thu |so )?(?<vi>dau tien|mot|hai(?! san\b)|ba|nhat|cuoi|tu|bon|nam|[0-9]+)|(?<en>first|second|third|last) (?:one|dish|item)|(?:the|your) (?<en>first|second|third|last)|(?:dish|item) (?:number )?(?<vi>[0-9]+))\b");
    private static readonly Regex SingularReference = Pattern(@"\b(?:mon (?:do|ay|nay|(?:(?:ban|ai) )?vua (?:noi|goi y|gioi thieu))|(?:mo ta|gioi thieu|huong vi cua) no|no (?:co huong vi|co vi|gia bao nhieu|con dat duoc)|(?:that|this) (?:dish|one|item)|you (?:just )?(?:suggested|recommended|mentioned)|(?:does|is|was|order|costs?|describe) it)\b");
    private static readonly Regex SelectReferencedDish = Pattern(@"^(?:(?:toi|minh|em|anh|chi) )?(?:muon (?:an|uong|goi|dat|chon)|chon|lay|goi|dat)\s+");
    private static readonly Regex PhotoRequest = Pattern(@"\b(?:xem (?:anh|hinh)|(?:anh|hinh) (?:cua |mon )|co (?:anh|hinh)|photo|picture|image)\b");
    private static readonly Regex ShortReference = Pattern(@"^\s*(?:vay |the )?(?:con khong|con hang khong|gia bao nhieu|bao nhieu|dat duoc khong|how much|still available|in stock)\s*\??\s*$");
    private static readonly Regex MultipleReference = Pattern(@"\b(?:ca hai mon|hai mon do|nhung mon do|both (?:ones|dishes|items)|those (?:dishes|items))\b");
    private static readonly Regex Drop = Pattern($@"\b(?:bo (?:mon|no|di)|dung (?:goi y|chon)|{UnwantedVietnamese}|remove|exclude|avoid|skip|don.t suggest)\b");
    private static readonly Regex DishGroup = Pattern($@"\b(?:{RestoreVietnamese}|{RestoreEnglish}|dung goi y|khong goi y|{UnwantedVietnamese}|tranh|bo|exclude|avoid|skip|don.t suggest)\s+(?:cac mon |nhung mon |mon |any )?(?<name>[\p{{L}}\p{{N}} ]+?)(?=\s+(?:nua|anymore|any more|again|please|for me|cho minh|cho toi|giup minh|va|nhung)\b|[.!?,;]|$)");
    private static readonly Regex PresentedLine = Pattern(@"^.+(?::\s*|\s+[—–-]\s+)(?:[0-9]|price not available|chua co gia)");
    private static readonly Regex Restore = Pattern($@"\b(?:{RestoreVietnamese}|{RestoreEnglish})\b");
    private static readonly Regex ClearBudget = Pattern(@"\b(?:khong (?:gioi han|can gioi han) gia|bo gioi han (?:gia|ngan sach)|ngan sach khong gioi han|no (?:price limit|budget limit)|any price|remove the budget)\b");
    private static readonly Regex Budget = Pattern(@"\b(?<op>it nhat|toi thieu|khong duoi|khong tren|tren|cao hon|lon hon|hon|duoi|thap hon|nho hon|toi da|khong qua|khong vuot qua|tam|khoang|ngan sach(?: la)?|at least|no less than|no more than|more than|greater than|above|over|under|below|less than|up to|at most|budget(?: of| is)?|around|about|mon nao(?: gia)?(?=\s+[0-9]+(?:[.,][0-9]{3})*\s*(?:k|nghin|ngan|thousand|vnd|dong|d)\b))\s*(?<amount>[0-9]+(?:[.,][0-9]{3})*)(?:\s*(?<scale>k|nghin|ngan|thousand)|\s*(?:vnd|dong|d))?\b(?![.,][0-9]|\s*(?:nguoi|khach|people|guests|persons)\b)");
    private static readonly Regex FoodFacts = Pattern(@"\b(?:allerg\w*|vegan|vegetarian|halal|kosher|gluten|spicy|spice|ingredient\w*|nut.free|dairy.free|di ung|an chay|thuan chay|(?:it|khong|do|mon|co) cay|cay khong|mon chay|thanh phan|nguyen lieu|co (?:chua |dung )?(?:dau phong|lac|hai san|sua|trung)|moi sung|sung moi|noi me day|noi man|noi ban|kho tho|khong an duoc|cannot eat|can.t eat|throat (?:closes|swells)|lips? swell|break out|food reaction)\b");
    private static readonly Regex Allergy = Pattern(@"\b(?:allerg\w*|di ung|moi sung|sung moi|noi me day|noi man|noi ban|kho tho|throat (?:closes|swells)|lips? swell|break out|food reaction)\b");
    private static readonly Regex DietaryRestriction = Pattern(@"\b(?:khong (?:an|dung) duoc|khong an cay|minh an chay|toi an chay|chi an chay|it cay|i (?:am|m) (?:vegan|vegetarian)|i can.t eat|i cannot eat|no spicy food|not (?:too )?spicy|avoid (?:spice|gluten|dairy))\b");
    private static readonly Regex ClearDiet = Pattern(@"\b(?:bo yeu cau (?:an chay|it cay|khong cay)|khong can (?:an chay|it cay|khong cay) nua|no longer need (?:mild|vegetarian|vegan))\b");
    private static readonly Regex Warm = Pattern(@"\b(?:am bung|am nguoi|nong bung|mon nong|gi nong|warm me up|warm (?:my|the) belly|something (?:warm|hot)|a hot meal)\b");
    private static readonly Regex Cool = Pattern(@"\b(?:mon (?:mat|lanh|nguoi)|gi (?:mat|lanh)|do uong (?:mat|lanh)|something (?:cold|chilled)|a (?:cold|chilled) (?:dish|drink))\b");
    private static readonly Regex AvoidWarm = Pattern(@"\b(?:(?:khong muon|khong thich|tranh|dung (?:goi y|chon)) (?:an |uong )?(?:mon |do uong )?nong|(?:avoid|no|don.t want(?: any)?|don.t suggest) (?:anything |a )?(?:hot|warm)(?: food| dishes| drinks| meals)?)\b");
    private static readonly Regex AvoidCool = Pattern(@"\b(?:(?:khong muon|khong thich|tranh|dung (?:goi y|chon)) (?:an |uong )?(?:mon |do uong )?(?:lanh|mat)|(?:avoid|no|don.t want(?: any)?|don.t suggest) (?:anything |a )?(?:cold|chilled)(?: food| dishes| drinks| meals)?)\b");
    private static readonly Regex Light = Pattern(@"\b(?:nhe bung|an nhe|mon nhe|thanh dam|light (?:meal|dish)|something light)\b");
    private static readonly Regex ClearAllPreferences = Pattern(@"\b(?:mon nao cung duoc|any kind of dish)\b");
    private static readonly Regex ClearTemperaturePreference = Pattern(@"\b(?:khong can (?:mon )?(?:nong|lanh|mat) nua|doesn.t have to be (?:hot|warm|cold|chilled))\b");
    private static readonly Regex ClearLightPreference = Pattern(@"\b(?:khong can (?:mon )?nhe(?: bung)? nua|doesn.t have to be light)\b");
    private static readonly Regex WarmDescription = Pattern(@"\b(?:phuc vu nong|dung nong|an nong|nong hoi|boc khoi|served hot|served warm|piping hot|hot soup|warm broth)\b");
    private static readonly Regex CoolDescription = Pattern(@"\b(?:phuc vu (?:lanh|mat|nguoi)|dung lanh|uong lanh|da lanh|served (?:cold|chilled|cool|at room temperature)|served over ice)\b");
    private static readonly Regex NegatedServingTemperature = Pattern(@"\b(?:khong (?:duoc )?(?:phuc vu|dung|an|uong) (?:nong|lanh|mat|nguoi)|(?:not|never) served (?:hot|warm|cold|chilled|cool))\b");
    private static readonly Regex LightDescription = Pattern(@"\b(?:nhe bung|mon nhe|thanh dam|light meal|light dish|light and fresh)\b");
    private static readonly Regex PriceQuery = Pattern(@"\b(?:gia|bao nhieu|duoi|re hon|price|cost|how much|under|below|cheaper)\b");
    private static readonly Regex AvailabilityQuery = Pattern(@"\b(?:con khong|con (?:hang|dat|ban)|het hang|dat duoc|available|in stock|sold out|can i order)\b");
    private static readonly Regex SelectionQuery = Pattern(@"\b(?:goi y|tim mon|mon nao|co mon|mon gi|mon (?:danh )?cho|goi (?:nhung |cac )?mon nao|an (?:nhung |cac )?mon gi|lua chon|what .+ (?:order|choose)|recommend|suggest|show (?:me )?(?:dishes|meals|options)|anything|something|alternatives?)\b");
    private static readonly Regex PartyCount = Pattern(@"\b(?:[1-9][0-9]?(?:\s*[-–/]\s*|\s+(?:(?:den|toi|to)\s+)?)(?=[1-9][0-9]?))?(?<count>[1-9][0-9]?|hai|ba|bon|tu|nam|sau|bay|tam|chin|muoi|two|three|four|five|six|seven|eight|nine|ten)\s*(?:nguoi|khach|people|guests|persons)\b");
    private static readonly Regex DrinksRequest = Pattern(@"\b(?:do uong|thuc uong|uong (?:nuoc|gi|mon gi)|nuoc (?:gi|nao|uong)|drinks?|beverages?)\b");
    private static readonly Regex DessertRequest = Pattern(@"\b(?:trang mieng|desserts?)\b");
    private static readonly Regex HotPotRequest = Pattern(@"\b(?:mon lau|(?:co|goi|muon|an|chon|tim) lau|(?:noi|loai) lau|lau (?:gi|nao|khong)|hot[ -]?pots?)\b");
    private static readonly Regex CourseOrder = Pattern(@"\b(?:muon|goi|chon|xem|co|tim|uong (?:nuoc gi|gi)|want|order|choose|show|have)\b");

    public static string? RequestedCourse(string question)
    {
        if (HotPotRequest.IsMatch(question))
        {
            return MealCourseClassifier.HotPot;
        }

        if (!WantsSelection(question) && !CourseOrder.IsMatch(question) && !AsksForAlternatives(question))
        {
            return null;
        }

        var drinks = DrinksRequest.IsMatch(question);
        var dessert = DessertRequest.IsMatch(question);
        if (drinks == dessert)
        {
            return null;
        }

        return drinks ? MealCourseClassifier.Drink : MealCourseClassifier.Dessert;
    }
    private static readonly Regex KeepBudget = Pattern(@"\b(?:giu (?:nguyen )?(?:muc gia|ngan sach)|ngan sach (?:cu|do|vua roi)|muc gia (?:cu|do|vua roi)|same budget|same price range)\b");
    private static readonly Regex AdditionalSelection = Pattern(
        @"\b(?:va|roi|dong thoi) (?:goi y|cho minh them|cho toi them)\b|\b(?:and|then|also) (?:recommend|suggest|find me)\b"
        + @"|(?:^|[.!?;,])\s*(?:(?:ban |vui long )?(?:goi y them|cho minh them|cho toi them)|(?:please )?(?:recommend|suggest|find me))\b");
    private static readonly Regex Alternatives = Pattern(
        @"\b(?:goi y (?:mon |cai |nuoc )?khac|mon (?:an |uong |nao |gi )?khac|doi mon(?: khac)?|chon mon khac|xem mon khac|thu mon khac|nuoc khac|do uong khac|cai khac|khac di|con mon (?:nao |gi )?khac|co mon (?:nao |gi )?khac|(?:mon lau|noi lau|lau|do uong|thuc uong|(?:mon )?trang mieng) (?:nao |gi )?khac|(?:khong thich|chan) (?:may |nhung |cac |hai |2 )?mon nay|thay the|thay vao do|instead|alternative|other (?:dish|option|hot[ -]?pot|drink|dessert)s?)\b");
    private static readonly Regex NegatedAlternatives = Pattern(
        @"\b(?:dung|khong can|khong muon|do not|don.t)\s+(?:goi y|de xuat|suggest|recommend)(?:\s+them)?\s+(?:(?:mon|mon lau|lau|do uong|thuc uong|(?:mon )?trang mieng) (?:nao )?khac|anything else|other (?:hot[ -]?pots?|drinks?|desserts?))\b");
    private static readonly Regex Cheaper = Pattern(@"\b(?:re hon|cheaper|less expensive)\b");
    private static readonly Regex Vietnamese = Pattern(@"\b(?:xin chao|cam on|tiep di|minh|chao ban|goi y|mon (?:do|ay|nay|thu|gi|nao|an|nong|nhe)|gia bao nhieu|bao nhieu|con hang|con khong|an gi|am bung|am nguoi|nhe bung|it cay|khong cay|khong an|dau phong|di ung|phuc vu|thuc don|nha hang|duoi|dat duoc|ke chuyen|viet cho|cho hoi)\b");

    private static readonly Regex English = Pattern(@"\b(?:what|which|how|is|are|does|please|i|my|safe|vegetarian|vegan|contain|gluten|spicy|recommend|suggest|price|available|hello|thanks|thank you|describe|description|compare|category)\b");
    private static readonly Regex Neutral = Pattern(@"^\s*(?:ok|okay|yes|no|hmm|uh|[0-9]+)\s*[.!?]*\s*$");

    public static bool IsLanguageNeutral(string message)
    {
        return Neutral.IsMatch(Fold(message));
    }

    public static string PreferredLanguage(string message)
    {
        var question = Fold(message);
        if (Vietnamese.IsMatch(question))
        {
            return "vi";
        }

        return English.IsMatch(question) ? "en" : "";
    }

    public static bool AsksFoodFacts(string question)
    {
        return FoodFacts.IsMatch(question) && !ClearDiet.IsMatch(question);
    }

    public static bool ClearsDiet(string question)
    {
        return ClearDiet.IsMatch(question);
    }

    public static string? RequestedPreference(string question)
    {
        if (ClearAllPreferences.IsMatch(question) || ClearTemperaturePreference.IsMatch(question))
        {
            return "none";
        }

        if (ClearLightPreference.IsMatch(question))
        {
            return null;
        }

        if (AvoidWarm.IsMatch(question) || (Cool.IsMatch(question) && !AvoidCool.IsMatch(question)))
        {
            return "cool";
        }

        if (AvoidCool.IsMatch(question) || Warm.IsMatch(question))
        {
            return "warm";
        }

        return Light.IsMatch(question) ? "light" : null;
    }

    public static bool AsksItemFacts(string question)
    {
        return PriceQuery.IsMatch(question) || AvailabilityQuery.IsMatch(question);
    }

    public static bool WantsSelection(string question)
    {
        return SelectionQuery.IsMatch(question);
    }

    public static bool ChoosesDish(string question)
    {
        return SelectReferencedDish.IsMatch(question);
    }

    public static bool HasDishPosition(string question)
    {
        return Ordinal.IsMatch(question);
    }

    public static bool AsksForPhoto(string question)
    {
        return PhotoRequest.IsMatch(question);
    }

    public static bool AsksForAdditionalSuggestions(string question)
    {
        return AdditionalSelection.IsMatch(question);
    }

    public static bool AsksForAlternatives(string question)
    {
        return Alternatives.IsMatch(question) && !NegatedAlternatives.IsMatch(question);
    }

    public static bool Restores(string question)
    {
        return Restore.IsMatch(question);
    }

    public static bool WantsCheaper(string question)
    {
        return Cheaper.IsMatch(question);
    }

    public static bool ExcludesDishes(string question)
    {
        return Drop.IsMatch(question) && !Restore.IsMatch(question);
    }

    public static bool MatchesPreference(MenuItemDTO item, ChatContextDTO state)
    {
        if (state.RequiresLightMeal && !LightDescription.IsMatch(Fold(item.Description ?? "")))
        {
            return false;
        }

        return MatchesPreference(item, state.Preference);
    }

    public static bool IsExcluded(MenuItemDTO item, ChatContextDTO state)
    {
        return state.ExcludedItems.Contains(item.ItemId)
            || state.ExcludedTerms.Any(term => (" " + WordSequence(Fold(item.ItemName)) + " ")
                .Contains(" " + term + " ", StringComparison.Ordinal));
    }

    private static bool MatchesPreference(MenuItemDTO item, string preference)
    {
        var description = Fold(item.Description ?? "");
        return preference switch
        {
            "warm" => WarmDescription.IsMatch(description) && !CoolDescription.IsMatch(description)
                && !NegatedServingTemperature.IsMatch(description),
            "cool" => CoolDescription.IsMatch(description) && !WarmDescription.IsMatch(description)
                && !NegatedServingTemperature.IsMatch(description),
            "light" => LightDescription.IsMatch(description),
            _ => true
        };
    }

    public static bool HasPriceFilter(string question)
    {
        return Budget.IsMatch(question);
    }

    public static int? MealPartySize(string question)
    {
        if (!WantsSelection(question))
        {
            return null;
        }

        var count = PartyCount.Match(question).Groups["count"].Value;
        return count switch
        {
            "hai" or "two" => 2,
            "ba" or "three" => 3,
            "bon" or "tu" or "four" => 4,
            "nam" or "five" => 5,
            "sau" or "six" => 6,
            "bay" or "seven" => 7,
            "tam" or "eight" => 8,
            "chin" or "nine" => 9,
            "muoi" or "ten" => 10,
            _ => int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null
        };
    }

    public static bool WithinBudget(MenuItemDTO item, ChatContextDTO context, decimal? cheaperThan)
    {
        if (context.MaximumPrice is decimal limit && (item.Price is not decimal amount
            || amount > limit || (context.StrictPriceLimit && amount == limit)))
        {
            return false;
        }

        if (context.MinimumPrice is decimal minimum && (item.Price is not decimal minimumCandidate
            || minimumCandidate < minimum || (context.StrictMinimumPrice && minimumCandidate == minimum)))
        {
            return false;
        }

        return cheaperThan is null || (item.Price is decimal price && price < cheaperThan);
    }

    public static ChatContextDTO FromHistory(IReadOnlyList<ConversationTurn> history, IReadOnlyList<MenuItemDTO> menu)
    {
        var context = new ChatContextDTO();
        foreach (var turn in history)
        {
            if (turn.Role == "assistant")
            {
                var prior = ReadPresentedLines(turn.Content, menu);
                if (prior.Length > 0)
                {
                    context = context with { PresentedItems = prior };
                }
            }
            else
            {
                var language = PreferredLanguage(turn.Content);
                if (language.Length > 0)
                {
                    context = context with { Language = language };
                }

                var question = Fold(turn.Content);
                var (refs, _) = References(question, NamedItems(question, menu), context.PresentedItems);
                context = Update(context, question, refs);
            }
        }

        return context;
    }

    public static ChatContextDTO FromNaturalHistory(IReadOnlyList<ConversationTurn> history, IReadOnlyList<MenuItemDTO> menu)
    {
        var context = new ChatContextDTO();
        foreach (var turn in history)
        {
            if (turn.Role == "assistant")
            {
                var prior = ReadPresentedLines(turn.Content, menu);
                if (prior.Length == 0)
                {
                    prior = ExtractMentionedDishes(Fold(turn.Content), menu).Take(MaximumPriorItems).ToArray();
                }

                if (prior.Length > 0)
                {
                    context = context with { PresentedItems = prior };
                }
            }
            else
            {
                var question = Fold(turn.Content);
                var (refs, _) = References(question, NamedItems(question, menu), context.PresentedItems);
                context = Update(context, question, refs);
            }
        }

        return context with { Language = "vi" };
    }

    public static IReadOnlyList<Guid> ExtractPresentedFromLastAssistant(IReadOnlyList<ConversationTurn> history, IReadOnlyList<MenuItemDTO> menu)
    {
        for (var index = history.Count - 1; index >= 0; index--)
        {
            if (history[index].Role != "assistant")
            {
                continue;
            }

            var presented = ReadPresentedLines(history[index].Content, menu);
            if (presented.Length > 0)
            {
                return presented;
            }

            var mentioned = ExtractMentionedDishes(Fold(history[index].Content), menu).Take(MaximumPriorItems).ToArray();
            if (mentioned.Length > 0)
            {
                return mentioned;
            }

            break;
        }

        return [];
    }

    public static IReadOnlyList<Guid> NamedItems(string question, IReadOnlyList<MenuItemDTO> menu)
    {
        var words = " " + WordSequence(question) + " ";
        return menu.Where(item =>
            {
                var name = WordSequence(Fold(item.ItemName));
                return name.Length > 0 && words.Contains(" " + name + " ", StringComparison.Ordinal);
            })
            .Select(item => item.ItemId).Distinct().ToArray();
    }

    public static IReadOnlyList<Guid> ExtractMentionedDishes(string foldedText, IReadOnlyList<MenuItemDTO> menu)
    {
        var words = " " + WordSequence(foldedText) + " ";
        return menu.Where(item =>
            {
                var fullName = WordSequence(Fold(item.ItemName));
                if (fullName.Length > 0 && words.Contains(" " + fullName + " ", StringComparison.Ordinal))
                {
                    return true;
                }

                var baseName = StripParentheticalSuffix(item.ItemName);
                if (baseName.Length == 0)
                {
                    return false;
                }

                var foldedBase = WordSequence(Fold(baseName));
                return foldedBase.Length >= 6
                    && foldedBase.Contains(' ', StringComparison.Ordinal)
                    && words.Contains(" " + foldedBase + " ", StringComparison.Ordinal);
            })
            .Select(item => item.ItemId)
            .Distinct()
            .ToArray();
    }

    public static string StripParentheticalSuffix(string itemName)
    {
        var openParen = itemName.IndexOf('(');
        if (openParen <= 0)
        {
            return string.Empty;
        }

        return itemName[..openParen].Trim();
    }

    public static (IReadOnlyList<Guid> Items, bool Ambiguous) References(
        string question, IReadOnlyList<Guid> named, IReadOnlyList<Guid> previous)
    {
        var positions = Ordinal.Matches(question);
        if (positions.Count > 0)
        {
            var selected = new List<Guid>();
            foreach (Match match in positions)
            {
                var position = match.Groups["vi"].Value + match.Groups["en"].Value;
                var index = position switch
                {
                    "2" or "hai" or "second" => 1,
                    "3" or "ba" or "third" => 2,
                    "cuoi" or "last" => previous.Count - 1,
                    "1" or "mot" or "nhat" or "dau tien" or "first" => 0,
                    _ => -1
                };
                if (index < 0 || index >= previous.Count || previous[index] == Guid.Empty)
                {
                    return ([], true);
                }

                selected.Add(previous[index]);
            }

            return (selected.Distinct().ToArray(), false);
        }

        if (named.Count > 0)
        {
            return (named, false);
        }

        if (MultipleReference.IsMatch(question))
        {
            return previous.Count > 1 && !previous.Contains(Guid.Empty) ? (previous, false) : ([], true);
        }

        if (SingularReference.IsMatch(question) || (previous.Count > 0 && ShortReference.IsMatch(question)))
        {
            return previous.Count == 1 && previous[0] != Guid.Empty ? (previous, false) : ([], true);
        }

        return ([], false);
    }

    public static ChatContextDTO Update(ChatContextDTO state, string question, IReadOnlyList<Guid> references)
    {
        var excludedTerms = state.ExcludedTerms;
        var term = DishGroup.Match(question).Groups["name"].Value.Trim();
        if (term.Length > 0 && term.Length <= 80 && !Ordinal.IsMatch("mon " + term)
            && !SingularReference.IsMatch("mon " + term)
            && term is not ("mon" or "do" or "khac" or "ra" or "no" or "it" or "that" or "this"))
        {
            excludedTerms = Restore.IsMatch(question)
                ? excludedTerms.Where(value => value != term).ToArray()
                : excludedTerms.Append(term).Distinct().TakeLast(12).ToArray();
        }

        var excluded = state.ExcludedItems;
        if (Restore.IsMatch(question))
        {
            excluded = excluded.Except(references).ToArray();
        }
        else if (ExcludesDishes(question))
        {
            excluded = excluded.Concat(references).Distinct().TakeLast(MaximumExclusions).ToArray();
        }

        if (AsksForAlternatives(question) && references.Count == 0 && !Restore.IsMatch(question))
        {
            excluded = excluded.Concat(state.PresentedItems).Where(id => id != Guid.Empty)
                .Distinct().TakeLast(MaximumExclusions).ToArray();
        }

        var minimum = state.MinimumPrice;
        var maximum = state.MaximumPrice;
        var strictMinimum = state.StrictMinimumPrice;
        var strictMaximum = state.StrictPriceLimit;
        var budgets = Budget.Matches(question);
        if (budgets.Count > 0 || ClearBudget.IsMatch(question)
            || (!KeepBudget.IsMatch(question) && (MealPartySize(question).HasValue
                || (RequestedCourse(question) is not null && !AsksForAlternatives(question)))))
        {
            minimum = null;
            maximum = null;
            strictMinimum = false;
            strictMaximum = false;
        }

        foreach (Match budget in budgets)
        {
            var digits = budget.Groups["amount"].Value.Replace(".", "").Replace(",", "");
            var scale = budget.Groups["scale"].Success ? 1000 : 1;
            if (!decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var amount)
                || amount > decimal.MaxValue / scale)
            {
                continue;
            }

            var op = budget.Groups["op"].Value;
            if (op is "mon nao" or "mon nao gia")
            {
                minimum = amount * scale;
                maximum = minimum;
                strictMinimum = false;
                strictMaximum = false;
                continue;
            }

            if (op is "tren" or "cao hon" or "lon hon" or "hon" or "more than" or "greater than" or "above" or "over"
                or "it nhat" or "toi thieu" or "khong duoi" or "at least" or "no less than")
            {
                minimum = amount * scale;
                strictMinimum = op is "tren" or "cao hon" or "lon hon" or "hon" or "more than" or "greater than" or "above" or "over";
            }
            else
            {
                maximum = amount * scale;
                strictMaximum = op is "duoi" or "thap hon" or "nho hon" or "under" or "below" or "less than";
            }
        }

        var preference = RequestedPreference(question) ?? state.Preference;
        var lightMeal = state.RequiresLightMeal || state.Preference == "light" || Light.IsMatch(question);
        if (preference == "light" && state.Preference is "warm" or "cool")
        {
            preference = state.Preference;
        }

        if (ClearAllPreferences.IsMatch(question) || ClearLightPreference.IsMatch(question))
        {
            lightMeal = false;
            if (preference == "light")
            {
                preference = "none";
            }
        }

        return state with
        {
            ExcludedTerms = excludedTerms,
            RequiresLightMeal = lightMeal,
            ExcludedItems = excluded,
            MinimumPrice = minimum,
            StrictMinimumPrice = strictMinimum,
            MaximumPrice = maximum,
            StrictPriceLimit = strictMaximum,
            Preference = preference,
            HasDietaryRestriction = !ClearDiet.IsMatch(question) && (state.HasDietaryRestriction || DietaryRestriction.IsMatch(question)),
            HasAllergyConcern = state.HasAllergyConcern || Allergy.IsMatch(question)
        };
    }

    public static string Fold(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character == 'đ' ? 'd' : character);
            }
        }

        return builder.ToString();
    }

    private static string WordSequence(string value)
    {
        return string.Join(" ", Regex.Matches(value, @"[\p{L}\p{N}]+").Select(match => match.Value));
    }

    private static Guid[] ReadPresentedLines(string content, IReadOnlyList<MenuItemDTO> menu)
    {
        return content.Split('\n')
            .Where(line => PresentedLine.IsMatch(Fold(line.TrimStart())))
            .Select(line => FindPresentedItem(line, menu) ?? Guid.Empty)
            .Take(MaximumPriorItems)
            .ToArray();
    }

    private static Guid? FindPresentedItem(string line, IReadOnlyList<MenuItemDTO> menu)
    {
        var text = line.TrimStart();
        var matches = menu.Where(item =>
        {
            var label = ChatText.ItemLabel(item.ItemName);
            if (!text.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var suffix = text.AsSpan(label.Length);
            return suffix.StartsWith(":") || suffix.StartsWith(" — ") || suffix.StartsWith(" – ") || suffix.StartsWith(" - ");
        }).Take(2).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0].ItemId,
            _ => Guid.Empty
        };
    }

    private static Regex Pattern(string pattern)
    {
        return new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}

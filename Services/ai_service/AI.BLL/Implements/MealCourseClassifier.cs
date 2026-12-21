using System.Text.RegularExpressions;
using AI.Common.DTOs;

namespace AI.BLL.Implements;

internal static class MealCourseClassifier
{
    public const string Main = "Món chính";
    public const string Starter = "Khai vị / Món ăn kèm";
    public const string Drink = "Đồ uống";
    public const string Dessert = "Tráng miệng";
    public const string HotPot = "Lẩu";
    public const string Other = "Món khác";

    private static readonly Regex SharingCategory = new(
        @"\b(?:mon chia se|mon dung chung|sharing plates?|family[- ]style)\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex HotPotCategory = new(
        @"\b(?:lau|hot[ -]?pots?)\b", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex HotPotName = new(
        @"^(?:(?:combo|set|noi)\s+)?(?:lau|hot[ -]?pot)\b|\bhot[ -]?pot$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex MixedFoodCategory = new(
        @"\b(?:com|mi|bun|pho|nuong|hap|khai vi|rice|noodles?|grill(?:ed)?|starters?)\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex DrinkCategory = new(
        @"^(?:nuoc|tra)$|\b(?:do uong|thuc uong|giai khat|nuoc (?:ngot|ep|suoi|khoang|dong chai|dua)|ca phe|cafe|coffee|tra (?:sua|trai cay|nong|lanh)|sinh to|bia|ruou|drinks?|beverages?|tea|soda|juices?|cocktails?|mocktails?)\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex DessertCategory = new(
        @"^(?:kem|che)(?:\s|$)|\b(?:trang mieng|banh ngot|trai cay|hoa qua|desserts?|sweets?|cakes?|puddings?|flan|fruit|ice cream)\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex DrinkName = new(
        @"^(?:tra|nuoc|ca phe|cafe|coffee|sinh to|bia|ruou|soda|juice|tea|cocktail|mocktail|coca|pepsi|sprite)\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool IsSharingDish(MenuItemDTO item)
    {
        var category = ChatConversation.Fold(item.CategoryName);
        return SharingCategory.IsMatch(category)
            || (HotPotCategory.IsMatch(category) && IsRequestedCategory(item, HotPot));
    }

    public static bool IsRequestedCategory(MenuItemDTO item, string course)
    {
        var category = ChatConversation.Fold(item.CategoryName);
        var name = ChatConversation.Fold(item.ItemName).Trim();
        if (course == HotPot)
        {
            return HotPotName.IsMatch(name)
                || (HotPotCategory.IsMatch(category) && !MixedFoodCategory.IsMatch(category));
        }

        var hasDrinks = DrinkCategory.IsMatch(category);
        var hasDesserts = DessertCategory.IsMatch(category);
        return course == Drink
            ? hasDrinks && (!hasDesserts || DrinkName.IsMatch(name))
            : hasDesserts && (!hasDrinks || (!DrinkName.IsMatch(name) && DessertCategory.IsMatch(name)));
    }

    private static readonly string[] DrinkKeywords =
    [
        "do uong", "thuc uong", "nuoc", "tra ", "tra-", "tra sua", "ca phe", "cafe", "coffee",
        "drink", "beverage", "bia", "ruou", "sinh to", "nuoc ep", "juice", "tea", "soda", "coca", "pepsi", "sprite"
    ];

    private static readonly string[] DessertKeywords =
    [
        "trang mieng", "dessert", "che ", "kem", "banh ngot", "trai cay", "hoa qua", "sweet", "cake", "pudding", "flan", "fruit"
    ];

    private static readonly string[] StarterKeywords =
    [
        "khai vi", "starter", "appetizer", "mon phu", "an kem", "side", "salad", "goi", "nem", "cha gio",
        "khoai tay", "fries", "snack", "sup ", "soup", "banh mi bo toi"
    ];

    private static readonly string[] MainKeywords =
    [
        "mon chinh", "main", "entree", "com", "pho", "bun", "mi ", "mien", "hu tieu", "banh canh",
        "lau", "nuong", "steak", "pasta", "pizza", "burger", "rice", "noodle", "beef", "chicken", "pork", "fish", "hai san", "seafood"
    ];

    public static string Classify(string? categoryName, string? itemName)
    {
        var category = " " + ChatConversation.Fold(categoryName ?? string.Empty) + " ";
        var name = " " + ChatConversation.Fold(itemName ?? string.Empty) + " ";

        if (ContainsAny(category, DrinkKeywords))
        {
            return Drink;
        }

        if (ContainsAny(category, DessertKeywords))
        {
            return Dessert;
        }

        if (ContainsAny(category, StarterKeywords))
        {
            return Starter;
        }

        if (ContainsAny(category, MainKeywords))
        {
            return Main;
        }

        if (ContainsAny(name, DrinkKeywords))
        {
            return Drink;
        }

        if (ContainsAny(name, DessertKeywords))
        {
            return Dessert;
        }

        if (ContainsAny(name, StarterKeywords))
        {
            return Starter;
        }

        if (ContainsAny(name, MainKeywords))
        {
            return Main;
        }

        return Other;
    }

    public static IReadOnlyList<string> MissingCourses(IReadOnlyCollection<string> presentCourses, IReadOnlyCollection<string> availableCourses)
    {
        var desiredOrder = new[] { Main, Drink, Starter, Dessert };
        var missing = new List<string>();
        foreach (var course in desiredOrder)
        {
            if (!presentCourses.Contains(course) && availableCourses.Contains(course))
            {
                missing.Add(course);
            }
        }

        return missing;
    }

    public static IReadOnlyList<MenuItemDTO> SelectComplementaryCandidates(
        IReadOnlyList<MenuItemDTO> eligible,
        IReadOnlyList<ModelCartLineDTO> cart,
        PopularMenuContextDTO insights,
        int maxCount)
    {
        var presentCourses = cart
            .Select(line => Classify(line.Category, line.Name))
            .Where(course => course != Other)
            .ToHashSet(StringComparer.Ordinal);

        var classified = eligible
            .Select(item => (Item: item, Course: Classify(item.CategoryName, item.ItemName)))
            .ToArray();

        var availableCourses = classified
            .Select(entry => entry.Course)
            .Where(course => course != Other)
            .ToHashSet(StringComparer.Ordinal);

        var missingCourses = MissingCourses(presentCourses, availableCourses);
        var missingPriority = missingCourses
            .Select((course, index) => (course, priority: 100 - index * 10))
            .ToDictionary(pair => pair.course, pair => pair.priority, StringComparer.Ordinal);

        var favoriteRank = insights.CustomerFavorites
            .Where(entry => entry.TotalQuantity > 0)
            .ToDictionary(entry => entry.ItemId, entry => entry.TotalQuantity);
        var popularRank = insights.RestaurantPopular
            .Where(entry => entry.TotalQuantity > 0)
            .ToDictionary(entry => entry.ItemId, entry => entry.TotalQuantity);

        var minimumPoolSize = Math.Min(3, eligible.Count);
        var missingEntries = classified
            .Where(entry => missingPriority.ContainsKey(entry.Course))
            .ToArray();

        var pool = missingEntries.Length >= minimumPoolSize
            ? missingEntries
            : BuildExpandedPool(classified, missingEntries, presentCourses, minimumPoolSize);

        var ranked = pool
            .OrderByDescending(entry => missingPriority.GetValueOrDefault(entry.Course, 0))
            .ThenByDescending(entry => !presentCourses.Contains(entry.Course) ? 1 : 0)
            .ThenByDescending(entry => favoriteRank.GetValueOrDefault(entry.Item.ItemId, 0))
            .ThenByDescending(entry => popularRank.GetValueOrDefault(entry.Item.ItemId, 0))
            .ThenBy(entry => entry.Item.ItemId)
            .ToList();

        // Round-robin interleave across distinct missing courses first so top candidates span complementary courses.
        var selected = new List<MenuItemDTO>();
        var usedIds = new HashSet<Guid>();
        var buckets = missingCourses
            .Select(course => new Queue<MenuItemDTO>(ranked.Where(value => value.Course == course).Select(value => value.Item)))
            .Where(queue => queue.Count > 0)
            .ToList();

        while (selected.Count < maxCount && buckets.Count > 0)
        {
            for (var index = 0; index < buckets.Count && selected.Count < maxCount; index++)
            {
                if (buckets[index].Count > 0)
                {
                    var item = buckets[index].Dequeue();
                    if (usedIds.Add(item.ItemId))
                    {
                        selected.Add(item);
                    }
                }
            }

            buckets.RemoveAll(queue => queue.Count == 0);
        }

        foreach (var entry in ranked)
        {
            if (selected.Count >= maxCount)
            {
                break;
            }

            if (usedIds.Add(entry.Item.ItemId))
            {
                selected.Add(entry.Item);
            }
        }

        return selected;
    }

    private static (MenuItemDTO Item, string Course)[] BuildExpandedPool(
        (MenuItemDTO Item, string Course)[] classified,
        (MenuItemDTO Item, string Course)[] missingEntries,
        HashSet<string> presentCourses,
        int minimumPoolSize)
    {
        var result = new List<(MenuItemDTO Item, string Course)>(missingEntries);
        var used = missingEntries.Select(entry => entry.Item.ItemId).ToHashSet();

        // If cart already has a drink, avoid adding more drinks while other dishes exist.
        foreach (var entry in classified)
        {
            if (used.Contains(entry.Item.ItemId))
            {
                continue;
            }

            if (presentCourses.Contains(Drink) && entry.Course == Drink)
            {
                continue;
            }

            if (presentCourses.Contains(Dessert) && entry.Course == Dessert)
            {
                continue;
            }

            result.Add(entry);
            used.Add(entry.Item.ItemId);
        }

        if (result.Count >= minimumPoolSize)
        {
            return result.ToArray();
        }

        foreach (var entry in classified)
        {
            if (used.Add(entry.Item.ItemId))
            {
                result.Add(entry);
            }
        }

        return result.ToArray();
    }

    private static bool ContainsAny(string text, string[] keywords)
    {
        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

using AI.Common.DTOs;

namespace AI.BLL.Implements;

internal static class MealCourseClassifier
{
    public const string Main = "Món chính";
    public const string Starter = "Khai vị / Món ăn kèm";
    public const string Drink = "Đồ uống";
    public const string Dessert = "Tráng miệng";
    public const string Other = "Món khác";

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
            .Select(item => new
            {
                Item = item,
                Course = Classify(item.CategoryName, item.ItemName)
            })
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

        var hasMissingDishes = classified.Any(entry => missingPriority.ContainsKey(entry.Course));
        var pool = hasMissingDishes && classified.Count(entry => missingPriority.ContainsKey(entry.Course)) >= Math.Min(3, eligible.Count)
            ? classified.Where(entry => missingPriority.ContainsKey(entry.Course) || entry.Course == Other).ToArray()
            : classified;

        var ranked = pool
            .OrderByDescending(entry => missingPriority.GetValueOrDefault(entry.Course, 0))
            .ThenByDescending(entry => favoriteRank.GetValueOrDefault(entry.Item.ItemId, 0))
            .ThenByDescending(entry => popularRank.GetValueOrDefault(entry.Item.ItemId, 0))
            .ThenBy(entry => entry.Item.ItemId)
            .ToList();

        // Interleave across distinct missing courses first so one category does not crowd out the rest.
        var selected = new List<MenuItemDTO>();
        var usedIds = new HashSet<Guid>();
        foreach (var course in missingCourses)
        {
            foreach (var entry in ranked.Where(value => value.Course == course).Take(3))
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

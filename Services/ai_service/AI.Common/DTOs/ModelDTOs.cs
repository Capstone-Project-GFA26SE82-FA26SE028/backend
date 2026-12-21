using System.Text.Json.Serialization;

namespace AI.Common.DTOs;

public sealed record ModelItemDTO(string Key, string Name, string Category, string? Description, decimal? Price, bool CanOrder)
{
    public string? ImageUrl { get; init; }
    public int? PreparationTimeMinutes { get; init; }
    public string? OptionSummary { get; init; }
    public int OrderedQuantity { get; init; }
    public bool IsTopOrdered { get; init; }
    public int CustomerOrderedQuantity { get; init; }
    public bool IsCustomerFavorite { get; init; }
}

public sealed record ModelCartLineDTO(string Name, string Category, int Quantity);

public sealed record ChatModelRequestDTO(string Message, IReadOnlyList<ConversationTurn> History, IReadOnlyList<ModelItemDTO> Menu)
{
    public IReadOnlyList<string?> PreviousItems { get; init; } = [];
    public IReadOnlyList<string> ReferencedItems { get; init; } = [];
    public IReadOnlyList<string> ExcludedItems { get; init; } = [];
    public IReadOnlyList<string> ExcludedDishNames { get; init; } = [];
    public IReadOnlyList<string> ExcludedTerms { get; init; } = [];
    public bool WantsAlternativeDishes { get; init; }
    public bool RequiresLightMeal { get; init; }
    public string Preference { get; init; } = "none";
    public string DefaultLanguage { get; init; } = "vi";
    public string? QuestionGuidance { get; init; }
    public int? PartySize { get; init; }
    public decimal? MaximumPrice { get; init; }
    public decimal? MinimumPrice { get; init; }
    public bool StrictMinimumPrice { get; init; }
    public bool StrictMaximumPrice { get; init; }
    public RestaurantChatContextDTO? RestaurantContext { get; init; }
    public string? MealPeriod { get; init; }
    public IReadOnlyList<string> TopOrderedSummary { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];
    public bool IsCustomerLoggedIn { get; init; }
    public string? CustomerName { get; init; }
    public IReadOnlyList<string> CustomerFavoriteSummary { get; init; } = [];
}

public sealed record RecommendationModelRequestDTO(
    IReadOnlyList<ModelCartLineDTO> Cart,
    IReadOnlyList<ModelItemDTO> Candidates,
    int Limit)
{
    public IReadOnlyList<string> PresentCourses { get; init; } = [];
    public IReadOnlyList<string> MissingCourses { get; init; } = [];
    public IReadOnlyList<string> CustomerFavorites { get; init; } = [];
    public IReadOnlyList<string> TopOrdered { get; init; } = [];
}

public sealed class ChatPlanDTO
{
    [JsonRequired]
    public string Intent { get; set; } = string.Empty;
    [JsonRequired]
    public string Language { get; set; } = "en";
    [JsonRequired]
    public string Preference { get; set; } = "none";
    [JsonRequired]
    public bool NeedsFoodVerification { get; set; }
    [JsonRequired]
    public bool RememberFoodRestriction { get; set; }
    [JsonRequired]
    public List<string> InformationKeys { get; set; } = [];
    [JsonRequired]
    public List<string> RecommendationKeys { get; set; } = [];
    [JsonRequired]
    public decimal? MaximumPrice { get; set; }
    public string? Reply { get; set; }
}

public sealed class ModelSuggestionDTO
{
    public string Key { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public static class RecommendationReasons
{
    public static IReadOnlyList<string> Allowed { get; } = Array.AsReadOnly(new[]
    {
        "Món ăn kèm để bạn cân nhắc cùng các món trong giỏ.",
        "Một lựa chọn thêm cho bữa ăn của bạn.",
        "Gợi ý dựa trên các món hiện có trong giỏ của bạn."
    });
}

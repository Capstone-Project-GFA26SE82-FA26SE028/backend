namespace AI.Common.DTOs;

public sealed record GuestContext(Guid TableSessionId, string Token)
{
    public Guid? RestaurantId { get; init; }

    public bool IsTakeaway => RestaurantId.HasValue && RestaurantId.Value != Guid.Empty && TableSessionId == Guid.Empty;
}

public sealed record VerifiedGuest(Guid TableSessionId, Guid GuestAccessId, Guid RestaurantId, DateTimeOffset ExpiresAt)
{
    public Guid? CustomerId { get; init; }
    public string? CustomerName { get; init; }
}

public sealed record ConversationTurn(string Role, string Content);

public sealed record ChatRequestDTO(GuestContext Guest, string Message, IReadOnlyList<ConversationTurn> History, string? ConversationContext = null);

public sealed record RecommendationRequestDTO(
    GuestContext Guest,
    Guid CartId,
    int Limit,
    IReadOnlyList<Guid>? ExcludeItemIds = null);

public sealed record MenuPageDTO(IReadOnlyList<MenuItemDTO> Items, int TotalCount);

public sealed class MenuItemDTO
{
    public Guid ItemId { get; set; }
    public Guid CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ImageUrl { get; set; }
    public decimal? Price { get; set; }
    public Guid? PriceId { get; set; }
    public string Availability { get; set; } = string.Empty;
    public bool CanOrder { get; set; }
    public string? UnavailableReason { get; set; }
    public string Channel { get; set; } = string.Empty;
    public DateTimeOffset EvaluatedAt { get; set; }
    public bool RequiresOptionSelection { get; set; }
    public int? PreparationTimeMinutes { get; set; }
    public string? OptionSummary { get; set; }
}

public sealed record PopularMenuItemDTO(Guid ItemId, int TotalQuantity, int OrderCount);

public sealed record PopularMenuContextDTO(
    IReadOnlyList<PopularMenuItemDTO> RestaurantPopular,
    IReadOnlyList<PopularMenuItemDTO> CustomerFavorites,
    bool IsCustomerAuthenticated,
    string? CustomerName);

public sealed record CartLineDTO(Guid ItemId, int Quantity);

public sealed record CartContextDTO(
    Guid CartId,
    Guid TableSessionId,
    Guid RestaurantId,
    DateTimeOffset ExpiresAt,
    string Version,
    IReadOnlyList<CartLineDTO> Items);

public sealed record SuggestedItemDTO(MenuItemDTO Item, string Reason);

public sealed record ChatResponseDTO(string Answer, IReadOnlyList<MenuItemDTO> Items, bool SearchLimited, DateTimeOffset EvaluatedAt, string ConversationContext);

public sealed record RecommendationResponseDTO(
    Guid CartId,
    string CartVersion,
    string Message,
    IReadOnlyList<SuggestedItemDTO> Items,
    bool SearchLimited,
    DateTimeOffset EvaluatedAt);

public sealed record MenuRecommendationRequestDTO(GuestContext Guest, int Limit);

public sealed record PersonalizedMenuItemDTO(
    MenuItemDTO Item,
    string Reason,
    string Badge,
    string Source,
    int OrderedQuantity);

public sealed record MenuRecommendationResponseDTO(
    string Headline,
    string MealPeriod,
    bool IsPersonalized,
    string? CustomerName,
    IReadOnlyList<PersonalizedMenuItemDTO> Items,
    DateTimeOffset EvaluatedAt);

public sealed record DishDescriptionRequestDTO(
    string ItemName,
    string CategoryName,
    IReadOnlyList<string> Ingredients,
    string? Notes = null);

public sealed record DishDescriptionResponseDTO(
    string Description,
    string ShortTag,
    bool GeneratedByAi,
    DateTimeOffset EvaluatedAt);

public sealed record HourlyTrafficMetricDTO(
    int Hour,
    string Label,
    int PaidOrders,
    decimal NetRevenue);

public sealed record TopDishMetricDTO(
    string ItemName,
    decimal Quantity,
    decimal NetSales,
    decimal? GrossProfit);

public sealed record ReportInsightsRequestDTO(
    Guid RestaurantId,
    string FromLocal,
    string ToLocal,
    decimal TotalRevenue,
    int TotalOrders,
    decimal DineInRevenue,
    decimal TakeawayRevenue,
    IReadOnlyList<HourlyTrafficMetricDTO> HourlyTraffic,
    IReadOnlyList<TopDishMetricDTO> TopDishes);

public sealed record ReportInsightsResponseDTO(
    string Summary,
    string PeakHoursSummary,
    IReadOnlyList<string> Highlights,
    IReadOnlyList<string> Recommendations,
    bool GeneratedByAi,
    DateTimeOffset EvaluatedAt);

using System.ComponentModel.DataAnnotations;

namespace ApiGateway.DTOs.AI;

public sealed class ConversationTurnDTO
{
    [Required]
    [RegularExpression("^(user|assistant)$")]
    public string Role { get; set; } = string.Empty;

    [Required]
    [StringLength(1000)]
    public string Content { get; set; } = string.Empty;
}

public sealed class ChatRequestDTO
{
    [Required]
    [StringLength(1000)]
    public string Message { get; set; } = string.Empty;

    [MaxLength(6)]
    public List<ConversationTurnDTO> History { get; set; } = [];

    [StringLength(4096)]
    public string? ConversationContext { get; set; }
}

public sealed class RecommendationRequestDTO
{
    [Range(1, 3)]
    public int Limit { get; set; } = 3;

    [MaxLength(50)]
    public List<Guid>? ExcludeItemIds { get; set; }
}

public sealed class MenuCardDTO
{
    public Guid ItemId { get; set; }
    public Guid CategoryId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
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
}

public sealed record ChatResponseDTO(string Answer, IReadOnlyList<MenuCardDTO> Items, bool SearchLimited, DateTimeOffset EvaluatedAt, string ConversationContext);

public sealed record SuggestedItemDTO(MenuCardDTO Item, string Reason);

public sealed record RecommendationResponseDTO(Guid CartId, string CartVersion, string Message, IReadOnlyList<SuggestedItemDTO> Items, bool SearchLimited, DateTimeOffset EvaluatedAt);

public sealed record PersonalizedMenuItemDTO(
    MenuCardDTO Item,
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

public sealed class DishDescriptionRequestDTO
{
    [Required]
    [StringLength(150, MinimumLength = 2)]
    public string ItemName { get; set; } = string.Empty;

    [StringLength(100)]
    public string CategoryName { get; set; } = string.Empty;

    [MaxLength(20)]
    public List<string> Ingredients { get; set; } = [];

    [StringLength(300)]
    public string? Notes { get; set; }
}

public sealed record DishDescriptionResponseDTO(
    string Description,
    string ShortTag,
    bool GeneratedByAi,
    DateTimeOffset EvaluatedAt);

public sealed class ReportInsightsRequestDTO
{
    [Required]
    [StringLength(64)]
    public string From { get; set; } = string.Empty;

    [Required]
    [StringLength(64)]
    public string To { get; set; } = string.Empty;

    [StringLength(32)]
    public string Channel { get; set; } = "all";

    [StringLength(32)]
    public string MethodCode { get; set; } = "all";

    [StringLength(64)]
    public string Shift { get; set; } = "all";
}

public sealed record HourlyTrafficSlotDTO(
    int Hour,
    string Label,
    int PaidOrders,
    decimal NetRevenue,
    decimal SharePercent,
    bool IsPeak);

public sealed record TopDishInsightDTO(
    Guid ItemId,
    string ItemName,
    decimal Quantity,
    decimal NetSales,
    decimal? GrossProfit);

public sealed record ReportInsightsResponseDTO(
    string FromLocal,
    string ToLocal,
    decimal TotalRevenue,
    int TotalOrders,
    decimal DineInRevenue,
    decimal TakeawayRevenue,
    string Summary,
    string PeakHoursSummary,
    IReadOnlyList<string> Highlights,
    IReadOnlyList<string> Recommendations,
    IReadOnlyList<HourlyTrafficSlotDTO> HourlyTraffic,
    IReadOnlyList<TopDishInsightDTO> TopDishes,
    bool GeneratedByAi,
    DateTimeOffset EvaluatedAt);

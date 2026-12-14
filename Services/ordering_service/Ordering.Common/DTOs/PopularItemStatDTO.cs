namespace Ordering.Common.DTOs;

public sealed record PopularItemStatDTO(Guid ItemId, int TotalQuantity, int OrderCount);

public sealed record PopularItemsResultDTO(
    Guid RestaurantId,
    List<PopularItemStatDTO> Items,
    List<PopularItemStatDTO> CustomerFavorites,
    bool IsCustomerAuthenticated,
    string? CustomerName);


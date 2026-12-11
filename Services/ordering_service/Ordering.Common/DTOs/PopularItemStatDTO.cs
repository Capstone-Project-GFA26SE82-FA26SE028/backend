namespace Ordering.Common.DTOs;

public sealed record PopularItemStatDTO(Guid ItemId, int TotalQuantity, int OrderCount);

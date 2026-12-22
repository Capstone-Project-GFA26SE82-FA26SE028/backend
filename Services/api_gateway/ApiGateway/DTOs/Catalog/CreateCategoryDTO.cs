namespace ApiGateway.DTOs.Catalog;

public sealed class CreateCategoryDTO
{
    public string? CategoryName { get; set; }
    public int? KitchenPriority { get; set; }
}

namespace ApiGateway.DTOs.Catalog;

public sealed class CategoryDTO
{
    public Guid CategoryId { get; set; }
    public string CategoryCode { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public int KitchenPriority { get; set; }
}

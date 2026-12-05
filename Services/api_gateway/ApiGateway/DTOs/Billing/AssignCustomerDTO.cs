namespace ApiGateway.DTOs.Billing;

public sealed class AssignCustomerDTO
{
    public Guid? CustomerId { get; set; }
    public string? PhoneNumber { get; set; }
}

public sealed class RedeemBillPointsDTO
{
    public int Points { get; set; }
}

public sealed class BillLoyaltyDTO
{
    public Guid CustomerId { get; set; }
    public string NormalizedPhone { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public Guid LoyaltyTierId { get; set; }
    public string LoyaltyTierName { get; set; } = string.Empty;
    public string LoyaltyTierCode { get; set; } = string.Empty;
    public decimal DiscountPercent { get; set; }
    public int AvailablePoints { get; set; }
    public decimal TotalSpent { get; set; }
    public decimal MoneyPerRedeemedPoint { get; set; }
}

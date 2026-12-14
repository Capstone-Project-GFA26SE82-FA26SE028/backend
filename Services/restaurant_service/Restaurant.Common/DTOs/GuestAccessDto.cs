namespace Restaurant.Common.DTOs;

public sealed class GuestAccessDto
{
    public Guid GuestAccessId { get; set; }
    public Guid TableSessionId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string Token { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public int? AvailablePoints { get; set; }
    public string? LoyaltyTierName { get; set; }
    public string LoyaltyLinkStatus { get; set; } = "NotRequested";
}

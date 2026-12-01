namespace Restaurant.Common.DTOs;

public sealed class GuestReceiptAccessDto
{
    public Guid TableSessionId { get; set; }
    public Guid RestaurantId { get; set; }
    public string SessionStatus { get; set; } = string.Empty;
    public DateTime? ClosedAt { get; set; }
    public Guid? CustomerId { get; set; }
}

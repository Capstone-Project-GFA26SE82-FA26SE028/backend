namespace Ordering.Common.DTOs;

public sealed class SubmitTakeawayDTO
{
    public Guid CartId { get; set; }
    public string CartVersion { get; set; } = "";
    public string PickupName { get; set; } = "";
    public string PickupPhone { get; set; } = "";
    public string FulfillmentType { get; set; } = "Pickup";
    public string? DeliveryAddress { get; set; }
    public decimal? DeliveryLatitude { get; set; }
    public decimal? DeliveryLongitude { get; set; }
    public string? DeliveryNote { get; set; }
    public string? DeliveryQuotationId { get; set; }
}

public sealed class TakeawayDeliveryQuoteRequestDTO
{
    public string DeliveryAddress { get; set; } = "";
    public decimal DeliveryLatitude { get; set; }
    public decimal DeliveryLongitude { get; set; }
    public string? ServiceType { get; set; }
}

public sealed class TakeawayDeliveryQuoteDTO
{
    public string QuotationId { get; set; } = "";
    public string ServiceType { get; set; } = "";
    public decimal FeeAmount { get; set; }
    public string Currency { get; set; } = "VND";
    public DateTimeOffset ExpiresAt { get; set; }
    public int? DistanceMeters { get; set; }
}

public sealed class OrderDeliveryDTO
{
    public string Provider { get; set; } = "";
    public string? QuotationId { get; set; }
    public string? ExternalOrderId { get; set; }
    public string ServiceType { get; set; } = "";
    public string Status { get; set; } = "";
    public decimal FeeAmount { get; set; }
    public string Currency { get; set; } = "VND";
    public string? ShareLink { get; set; }
    public string? DriverId { get; set; }
    public string? DriverName { get; set; }
    public string? DriverPhone { get; set; }
    public string? DriverPlate { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed record LalamoveWebhookResultDTO(
    bool Received,
    Guid? OrderId = null,
    Guid? RestaurantId = null,
    Guid? CustomerUserId = null,
    string? OrderStatus = null,
    string? DeliveryStatus = null);

public sealed record TakeawayRealtimeUpdateDTO(
    Guid OrderId,
    Guid RestaurantId,
    Guid? CustomerUserId,
    string Action,
    string? OrderStatus,
    string? PaymentStatus,
    string? DeliveryStatus);

public sealed record TakeawayPaymentResult(string Status, string? CheckoutUrl, DateTimeOffset? PaidAt,
    DateTimeOffset? RefundedAt, string? RefundReference, string? RefundEvidence = null);

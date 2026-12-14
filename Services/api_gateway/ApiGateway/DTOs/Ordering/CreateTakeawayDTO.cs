using System.Text.Json.Serialization;

namespace ApiGateway.DTOs.Ordering;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CreateTakeawayDTO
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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TakeawayDeliveryActionDTO
{
    public string Version { get; set; } = "";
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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TakeawayActionDTO
{
    public string Version { get; set; } = "";
    public string Reason { get; set; } = "";
    public string PickupCode { get; set; } = "";
    public bool HandoverConfirmed { get; set; }
    public string RefundReference { get; set; } = "";
    public string RefundEvidence { get; set; } = "";
}

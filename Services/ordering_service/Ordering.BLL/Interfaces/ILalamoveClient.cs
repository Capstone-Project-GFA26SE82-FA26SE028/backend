namespace Ordering.BLL.Interfaces;

public sealed record LalamoveStop(decimal Latitude, decimal Longitude, string Address);

public sealed record LalamoveQuotationResult(
    string QuotationId,
    string ServiceType,
    decimal FeeAmount,
    string Currency,
    DateTimeOffset ExpiresAt,
    string PickupStopId,
    string DropoffStopId,
    int? DistanceMeters);

public sealed record LalamoveOrderDispatchCommand(
    string QuotationId,
    string PickupStopId,
    string SenderName,
    string SenderPhone,
    string DropoffStopId,
    string RecipientName,
    string RecipientPhone,
    string? Remarks,
    string PartnerOrderId);

public sealed record LalamoveOrderSnapshot(
    string ExternalOrderId,
    string Status,
    decimal? FeeAmount,
    string? Currency,
    string? ShareLink,
    string? DriverId,
    string? DriverName,
    string? DriverPhone,
    string? DriverPlate);

public sealed record LalamoveDriverSnapshot(
    string DriverId,
    string? Name,
    string? Phone,
    string? PlateNumber);

public sealed record LalamoveWebhookEvent(
    string EventId,
    string EventType,
    long Timestamp,
    string ExternalOrderId,
    string? Status,
    string? ShareLink,
    string? DriverId);

public interface ILalamoveClient
{
    bool IsConfigured { get; }

    Task<LalamoveQuotationResult> GetQuotationAsync(
        LalamoveStop pickup,
        LalamoveStop dropoff,
        string? serviceType,
        CancellationToken ct);

    Task<LalamoveOrderSnapshot> CreateOrderAsync(
        LalamoveOrderDispatchCommand command,
        CancellationToken ct);

    Task<LalamoveOrderSnapshot> GetOrderAsync(string externalOrderId, CancellationToken ct);

    Task<LalamoveDriverSnapshot?> GetDriverAsync(string externalOrderId, string driverId, CancellationToken ct);

    Task CancelOrderAsync(string externalOrderId, CancellationToken ct);

    bool TryVerifyAndParseWebhook(string rawBody, string requestPath, out LalamoveWebhookEvent? webhookEvent);
}

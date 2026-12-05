using System.Text.Json;
using System.Text.Json.Serialization;

namespace Billing.Common.DTOs;

public sealed record OnlineReportSnapshotDTO(
    [property: JsonRequired] int Version,
    [property: JsonRequired] Guid OrderId,
    [property: JsonRequired] Guid RestaurantId,
    [property: JsonRequired] decimal SubTotal,
    [property: JsonRequired] decimal DiscountAmount,
    [property: JsonRequired] decimal VatAmount,
    [property: JsonRequired] decimal ServiceAmount,
    [property: JsonRequired] decimal TotalAmount)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static OnlineReportSnapshotDTO? Read(string? value, Guid orderId, Guid restaurantId, decimal amount)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 8192)
        {
            return null;
        }

        try
        {
            var snapshot = JsonSerializer.Deserialize<OnlineReportSnapshotDTO>(value, Json);
            if (snapshot is null || snapshot.Version != 1 || snapshot.OrderId != orderId
                || snapshot.RestaurantId != restaurantId || snapshot.SubTotal <= 0 || snapshot.DiscountAmount < 0
                || snapshot.DiscountAmount > snapshot.SubTotal || snapshot.VatAmount < 0 || snapshot.ServiceAmount < 0
                || snapshot.TotalAmount != amount || decimal.Round(snapshot.SubTotal - snapshot.DiscountAmount
                    + snapshot.VatAmount + snapshot.ServiceAmount, 0, MidpointRounding.AwayFromZero) != amount)
            {
                return null;
            }

            return snapshot;
        }
        catch (Exception error) when (error is JsonException or OverflowException or ArgumentException)
        {
            return null;
        }
    }
}

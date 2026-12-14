namespace ApiGateway.Realtime;

internal static class CashierRealtimeExtensions
{
    public static Task PublishCashierAsync(
        this IRestaurantStaffRealtimePublisher? publisher,
        string? restaurantId,
        string scope,
        string action,
        CancellationToken ct,
        Guid? billId = null,
        Guid? paymentId = null,
        Guid? orderId = null,
        Guid? tableSessionId = null)
    {
        if (publisher is null || !Guid.TryParse(restaurantId, out var parsedRestaurantId) || parsedRestaurantId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return publisher.PublishCashierUpdatedAsync(new RestaurantStaffRealtimeEvent
        {
            RestaurantId = parsedRestaurantId,
            Scope = scope,
            Action = action,
            BillId = billId,
            PaymentId = paymentId,
            OrderId = orderId,
            TableSessionId = tableSessionId
        }, ct);
    }

    public static Guid? ParseGuidOrNull(string? value)
    {
        return Guid.TryParse(value, out var parsed) && parsed != Guid.Empty ? parsed : null;
    }
}

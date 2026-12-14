namespace ApiGateway.Realtime;

internal static class KitchenRealtimeExtensions
{
    public static async Task PublishKitchenUpdatedAsync(
        this IKitchenRealtimePublisher? publisher,
        IRestaurantStaffScopeResolver? scopeResolver,
        HttpContext? httpContext,
        string action,
        CancellationToken ct,
        Guid? orderId = null,
        Guid? kitchenTaskId = null,
        Guid[]? kitchenStationIds = null)
    {
        if (publisher is null || scopeResolver is null)
        {
            return;
        }

        var restaurantId = await scopeResolver.ResolveRestaurantIdAsync(httpContext, ct);
        if (!restaurantId.HasValue || restaurantId.Value == Guid.Empty)
        {
            return;
        }

        await publisher.PublishKitchenUpdatedAsync(new KitchenRealtimeEvent
        {
            RestaurantId = restaurantId.Value,
            OrderId = orderId,
            KitchenTaskId = kitchenTaskId,
            KitchenStationIds = kitchenStationIds,
            Action = action
        }, ct);
    }
}

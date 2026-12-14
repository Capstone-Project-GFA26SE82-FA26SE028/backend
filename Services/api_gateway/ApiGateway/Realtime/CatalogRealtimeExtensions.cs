namespace ApiGateway.Realtime;

internal static class CatalogRealtimeExtensions
{
    public static async Task PublishMenuUpdatedAsync(
        this IMenuRealtimePublisher? publisher,
        IRestaurantStaffScopeResolver? scopeResolver,
        HttpContext? httpContext,
        string action,
        CancellationToken ct,
        Guid? itemId = null,
        Guid? categoryId = null,
        Guid? optionId = null,
        Guid? optionGroupId = null,
        string? availability = null)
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

        await publisher.PublishMenuUpdatedAsync(new MenuRealtimeEvent
        {
            RestaurantId = restaurantId.Value,
            Action = action,
            ItemId = itemId,
            CategoryId = categoryId,
            OptionId = optionId,
            OptionGroupId = optionGroupId,
            Availability = availability
        }, ct);
    }
}

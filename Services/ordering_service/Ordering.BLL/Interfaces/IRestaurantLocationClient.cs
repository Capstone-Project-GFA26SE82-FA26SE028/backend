namespace Ordering.BLL.Interfaces;

public sealed record RestaurantLocationInfo(
    Guid RestaurantId,
    string Name,
    string Address,
    string Hotline,
    decimal? Latitude,
    decimal? Longitude);

public interface IRestaurantLocationClient
{
    Task<RestaurantLocationInfo> GetLocationAsync(Guid restaurantId, CancellationToken ct);
}

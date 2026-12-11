using System.Globalization;
using Backend.Contracts.Restaurant;
using Microsoft.Extensions.Options;
using Ordering.BLL.Interfaces;
using Ordering.Common.Exceptions;
using Ordering.Common.Settings;

namespace Ordering.API.Clients;

public sealed class RestaurantLocationClient(
    RestaurantGrpc.RestaurantGrpcClient client,
    IOptions<OrderingSettings> settings) : IRestaurantLocationClient
{
    public async Task<RestaurantLocationInfo> GetLocationAsync(Guid restaurantId, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(settings.Value.DependencyTimeoutSeconds);
        var reply = await client.GetLocationAsync(
            new IdRequest { Id = restaurantId.ToString() },
            deadline: deadline,
            cancellationToken: ct);
        decimal? lat = reply.HasLatitude && decimal.TryParse(reply.Latitude, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedLat)
            ? parsedLat
            : null;
        decimal? lng = reply.HasLongitude && decimal.TryParse(reply.Longitude, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedLng)
            ? parsedLng
            : null;
        if (!Guid.TryParse(reply.RestaurantId, out var parsedId) || parsedId == Guid.Empty)
        {
            throw new OrderingException(502, "Phản hồi thông tin địa điểm nhà hàng không hợp lệ.");
        }

        return new RestaurantLocationInfo(
            parsedId,
            reply.RestaurantName,
            reply.Address,
            reply.Hotline,
            lat,
            lng);
    }
}

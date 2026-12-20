using System.Globalization;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Settings;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace AI.API.Clients;

public sealed class RestaurantChatClient(
    RestaurantGrpc.RestaurantGrpcClient client,
    IOptions<AISettings> settings,
    TimeProvider clock,
    ILogger<RestaurantChatClient> logger) : IRestaurantChatClient
{
    public async Task<RestaurantChatProfile?> ReadAsync(Guid restaurantId, CancellationToken ct)
    {
        try
        {
            var reply = await client.GetLocationAsync(new IdRequest { Id = restaurantId.ToString() },
                deadline: clock.GetUtcNow().UtcDateTime.AddSeconds(settings.Value.DependencyTimeoutSeconds),
                cancellationToken: ct);
            if (!Guid.TryParse(reply.RestaurantId, out var returnedId) || returnedId != restaurantId)
            {
                return null;
            }

            var hours = new List<RestaurantOpeningHour>();
            foreach (var hour in reply.OpeningHours)
            {
                if (hour.DayOfWeek is < 0 or > 6
                    || !TimeOnly.TryParseExact(hour.OpenAt, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var opens)
                    || !TimeOnly.TryParseExact(hour.CloseAt, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var closes)
                    || opens >= closes)
                {
                    hours.Clear();
                    break;
                }

                hours.Add(new RestaurantOpeningHour((DayOfWeek)hour.DayOfWeek, opens, closes));
            }

            return new RestaurantChatProfile(reply.RestaurantName, reply.Address, reply.Hotline, reply.TimeZone, hours);
        }
        catch (RpcException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Restaurant chat context unavailable with status {StatusCode}", ex.StatusCode);
            return null;
        }
    }
}

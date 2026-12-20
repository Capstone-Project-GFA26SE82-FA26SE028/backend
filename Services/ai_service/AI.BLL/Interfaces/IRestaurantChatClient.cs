using AI.Common.DTOs;

namespace AI.BLL.Interfaces;

public interface IRestaurantChatClient
{
    Task<RestaurantChatProfile?> ReadAsync(Guid restaurantId, CancellationToken ct);
}

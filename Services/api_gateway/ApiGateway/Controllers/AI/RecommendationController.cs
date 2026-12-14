using ApiGateway.DTOs.AI;
using ApiGateway.Settings;
using Backend.Contracts.AI;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ApiGateway.Controllers.AI;

[ApiController]
[Route("api/ai/table-sessions/{sessionId:guid}/carts/{cartId:guid}/recommendations")]
public sealed class RecommendationController(RecommendationGrpc.RecommendationGrpcClient client, IOptions<AIClientSettings> settings) : AssistantControllerBase(settings)
{
    [HttpPost]
    public Task<IActionResult> Recommend(Guid sessionId, Guid cartId, RecommendationRequestDTO body, CancellationToken ct)
    {
        return HandleRecommend(Access(sessionId), cartId, body, ct);
    }

    [HttpPost("/api/ai/restaurants/{restaurantId:guid}/carts/{cartId:guid}/recommendations")]
    public Task<IActionResult> RecommendTakeaway(Guid restaurantId, Guid cartId, RecommendationRequestDTO body, CancellationToken ct)
    {
        return HandleRecommend(TakeawayAccess(restaurantId), cartId, body, ct);
    }

    [HttpGet("/api/ai/table-sessions/{sessionId:guid}/menu-recommendations")]
    public Task<IActionResult> RecommendMenuDineIn(Guid sessionId, [FromQuery] int limit = 4, CancellationToken ct = default)
    {
        return HandleMenuRecommend(Access(sessionId), limit, ct);
    }

    [HttpGet("/api/ai/restaurants/{restaurantId:guid}/menu-recommendations")]
    public Task<IActionResult> RecommendMenuTakeaway(Guid restaurantId, [FromQuery] int limit = 4, CancellationToken ct = default)
    {
        return HandleMenuRecommend(TakeawayAccess(restaurantId), limit, ct);
    }

    private Task<IActionResult> HandleMenuRecommend(GuestAccess access, int limit, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var result = await client.RecommendMenuAsync(new MenuRecommendationRequest
            {
                Access = access,
                Limit = limit
            }, options);
            return new MenuRecommendationResponseDTO(
                result.Headline,
                result.MealPeriod,
                result.IsPersonalized,
                result.HasCustomerName ? result.CustomerName : null,
                result.Items.Select(item => new PersonalizedMenuItemDTO(
                    Card(item.Item),
                    item.Reason,
                    item.Badge,
                    item.Source,
                    item.OrderedQuantity)).ToArray(),
                DateTimeOffset.Parse(result.EvaluatedAt, System.Globalization.CultureInfo.InvariantCulture));
        }, ct);
    }

    private Task<IActionResult> HandleRecommend(GuestAccess access, Guid cartId, RecommendationRequestDTO body, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var request = new RecommendationRequest
            {
                Access = access,
                CartId = cartId.ToString(),
                Limit = body.Limit
            };
            if (body.ExcludeItemIds is not null)
            {
                request.ExcludeItemIds.AddRange(body.ExcludeItemIds
                    .Where(id => id != Guid.Empty)
                    .Distinct()
                    .Take(50)
                    .Select(id => id.ToString()));
            }

            var result = await client.RecommendAsync(request, options);
            return new RecommendationResponseDTO(Guid.Parse(result.CartId), result.CartVersion, result.Message,
                result.Items.Select(item => new SuggestedItemDTO(Card(item.Item), item.Reason)).ToArray(),
                result.SearchLimited, DateTimeOffset.Parse(result.EvaluatedAt, System.Globalization.CultureInfo.InvariantCulture));
        }, ct);
    }
}

using System.Globalization;
using ApiGateway.DTOs.Customer;
using ApiGateway.Realtime;
using ApiGateway.Swagger;
using Backend.Contracts.Customer;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Pagination;

namespace ApiGateway.Controllers.Customer;

[ApiController]
[Route("api/restaurants/{restaurantId:guid}/loyalty")]
[RequireBearerToken]
public sealed class ManagerLoyaltyController(
    CustomerGrpc.CustomerGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null) : CustomerControllerBase
{
    [HttpGet("tiers")]
    public Task<IActionResult> GetTiers(Guid restaurantId, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetRestaurantTiersAsync(new RestaurantTierListRequest
            {
                RestaurantId = restaurantId.ToString()
            }, ScopedOptions(restaurantId, ct));

            return reply.Items.Select(MapTier);
        }, ct);
    }

    [HttpPost("tiers")]
    public Task<IActionResult> CreateTier(Guid restaurantId, [FromBody] SaveLoyaltyTierRequestDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.CreateTierAsync(new CreateLoyaltyTierRequest
            {
                RestaurantId = restaurantId.ToString(),
                LoyaltyTierCode = body.LoyaltyTierCode,
                LoyaltyTierName = body.LoyaltyTierName,
                RequiredSpend = body.RequiredSpend.ToString("0.##", CultureInfo.InvariantCulture),
                DiscountPercent = body.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)
            }, ScopedOptions(restaurantId, ct));

            var mapped = MapTier(reply);
            await staffRealtimePublisher.PublishCashierAsync(restaurantId.ToString(), "loyalty", "tier_created", ct);
            return mapped;
        }, ct, 201);
    }

    [HttpPut("tiers/{tierId:guid}")]
    public Task<IActionResult> UpdateTier(Guid restaurantId, Guid tierId, [FromBody] SaveLoyaltyTierRequestDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.UpdateTierAsync(new UpdateLoyaltyTierRequest
            {
                RestaurantId = restaurantId.ToString(),
                LoyaltyTierId = tierId.ToString(),
                LoyaltyTierCode = body.LoyaltyTierCode,
                LoyaltyTierName = body.LoyaltyTierName,
                RequiredSpend = body.RequiredSpend.ToString("0.##", CultureInfo.InvariantCulture),
                DiscountPercent = body.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)
            }, ScopedOptions(restaurantId, ct));

            var mapped = MapTier(reply);
            await staffRealtimePublisher.PublishCashierAsync(restaurantId.ToString(), "loyalty", "tier_updated", ct);
            return mapped;
        }, ct);
    }

    [HttpDelete("tiers/{tierId:guid}")]
    public Task<IActionResult> DeleteTier(Guid restaurantId, Guid tierId, CancellationToken ct)
    {
        return Execute(async () =>
        {
            await client.DeleteTierAsync(new DeleteLoyaltyTierRequest
            {
                RestaurantId = restaurantId.ToString(),
                LoyaltyTierId = tierId.ToString()
            }, ScopedOptions(restaurantId, ct));

            await staffRealtimePublisher.PublishCashierAsync(restaurantId.ToString(), "loyalty", "tier_deleted", ct);
            return new { success = true, message = "Đã xóa hạng thành viên thành công." };
        }, ct);
    }

    [HttpGet("policy")]
    public Task<IActionResult> GetPolicy(Guid restaurantId, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetRestaurantPolicyAsync(new RestaurantPolicyRequest
            {
                RestaurantId = restaurantId.ToString()
            }, ScopedOptions(restaurantId, ct));

            var mapped = MapPolicy(reply, restaurantId);
            return mapped;
        }, ct);
    }

    [HttpPut("policy")]
    public Task<IActionResult> SavePolicy(Guid restaurantId, [FromBody] SaveLoyaltyPolicyRequestDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.SavePolicyAsync(new SaveLoyaltyPolicyRequest
            {
                RestaurantId = restaurantId.ToString(),
                SpendPerPoint = body.SpendPerPoint.ToString("0.##", CultureInfo.InvariantCulture),
                MoneyPerRedeemedPoint = body.MoneyPerRedeemedPoint.ToString("0.##", CultureInfo.InvariantCulture)
            }, ScopedOptions(restaurantId, ct));

            var mapped = MapPolicy(reply, restaurantId);
            await staffRealtimePublisher.PublishCashierAsync(restaurantId.ToString(), "loyalty", "policy_updated", ct);
            return mapped;
        }, ct);
    }

    [HttpGet("customers")]
    public Task<IActionResult> GetCustomers(
        Guid restaurantId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        return Execute(async () =>
        {
            var request = new CustomerListRequest
            {
                RestaurantId = restaurantId.ToString(),
                Page = page,
                PageSize = pageSize
            };
            if (!string.IsNullOrWhiteSpace(search))
            {
                request.Keyword = search.Trim();
            }

            var reply = await client.GetRestaurantCustomersAsync(request, ScopedOptions(restaurantId, ct));
            var items = reply.Items.Select(MapMember).ToArray();
            return new PagedResult<LoyaltyMemberResponseDTO>(items, reply.TotalCount, reply.Page, reply.PageSize);
        }, ct);
    }

    private CallOptions ScopedOptions(Guid restaurantId, CancellationToken ct)
    {
        var headers = new Metadata
        {
            { "x-restaurant-id", restaurantId.ToString() }
        };

        var auth = Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(auth))
        {
            headers.Add("authorization", auth);
        }

        return new CallOptions(headers, DateTime.UtcNow.AddSeconds(15), ct);
    }

    private static LoyaltyTierResponseDTO MapTier(LoyaltyTierInfo item) => new()
    {
        LoyaltyTierId = Guid.TryParse(item.LoyaltyTierId, out var id) ? id : Guid.Empty,
        LoyaltyTierCode = item.LoyaltyTierCode,
        LoyaltyTierName = item.LoyaltyTierName,
        RequiredSpend = decimal.TryParse(item.RequiredSpend, NumberStyles.Any, CultureInfo.InvariantCulture, out var spend) ? spend : 0m,
        DiscountPercent = decimal.TryParse(item.DiscountPercent, NumberStyles.Any, CultureInfo.InvariantCulture, out var discount) ? discount : 0m
    };

    private static LoyaltyPolicyResponseDTO MapPolicy(LoyaltyPolicyInfo item, Guid restaurantId) => new()
    {
        PolicyId = Guid.TryParse(item.PolicyId, out var id) ? id : Guid.Empty,
        RestaurantId = Guid.TryParse(item.RestaurantId, out var rid) ? rid : restaurantId,
        Version = item.Version,
        SpendPerPoint = decimal.TryParse(item.SpendPerPoint, NumberStyles.Any, CultureInfo.InvariantCulture, out var spend) ? spend : 0m,
        MoneyPerRedeemedPoint = decimal.TryParse(item.MoneyPerRedeemedPoint, NumberStyles.Any, CultureInfo.InvariantCulture, out var money) ? money : 0m,
        EffectiveFrom = DateTimeOffset.TryParse(item.EffectiveFrom, out var dto) ? dto : DateTimeOffset.UtcNow
    };

    private static LoyaltyMemberResponseDTO MapMember(CustomerInfo item) => new()
    {
        CustomerId = Guid.TryParse(item.CustomerId, out var id) ? id : Guid.Empty,
        NormalizedPhone = item.NormalizedPhone,
        CustomerName = item.CustomerName,
        LoyaltyTierId = Guid.TryParse(item.LoyaltyTierId, out var tierId) ? tierId : Guid.Empty,
        LoyaltyTierName = item.LoyaltyTierName,
        LoyaltyTierCode = item.LoyaltyTierCode,
        DiscountPercent = decimal.TryParse(item.DiscountPercent, NumberStyles.Any, CultureInfo.InvariantCulture, out var discount) ? discount : 0m,
        AvailablePoints = item.AvailablePoints,
        TotalSpent = decimal.TryParse(item.TotalSpent, NumberStyles.Any, CultureInfo.InvariantCulture, out var spent) ? spent : 0m,
        MoneyPerRedeemedPoint = item.HasMoneyPerRedeemedPoint && decimal.TryParse(item.MoneyPerRedeemedPoint, NumberStyles.Any, CultureInfo.InvariantCulture, out var rate) ? rate : 100m
    };
}

using System.Globalization;
using ApiGateway.DTOs.Customer;
using ApiGateway.Realtime;
using Backend.Contracts.Customer;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.Customer;

[ApiController]
[Route("api/customers")]
public sealed class CustomerController(
    Backend.Contracts.Customer.CustomerGrpc.CustomerGrpcClient client,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    IRestaurantStaffScopeResolver? scopeResolver = null) : CustomerControllerBase
{
    [HttpPost]
    public Task<IActionResult> Create([FromBody] CreateCustomerRequestDTO request, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetOrCreateAsync(new CreateCustomerRequest
            {
                Phone = request.PhoneNumber ?? string.Empty,
                Name = request.CustomerName ?? string.Empty
            }, Options(ct));

            await PublishLoyaltyUpdateAsync("customer_upserted", ct);
            return MapCustomer(reply);
        }, ct, 201);
    }

    [HttpGet("by-phone/{phone}")]
    public Task<IActionResult> GetByPhone(string phone, [FromQuery] Guid? tableSessionId, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new PhoneRequest
            {
                Phone = phone
            };
            if (tableSessionId.HasValue)
            {
                if (tableSessionId == Guid.Empty)
                {
                    return BadRequest(new ResponseDTO("Mã phiên bàn không hợp lệ.", 400));
                }

                var token = Request.Cookies[$"guest_access_{tableSessionId.Value:N}"];
                if (string.IsNullOrEmpty(token))
                {
                    return Unauthorized(new ResponseDTO("Vui lòng tham gia phiên bàn trước khi tra điểm.", 401));
                }

                request.TableSessionId = tableSessionId.Value.ToString();
                request.GuestToken = token;
            }

            var reply = await client.GetByPhoneAsync(request, Options(ct));
            return MapCustomer(reply);
        }, ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetByIdAsync(new CustomerIdRequest
            {
                CustomerId = id.ToString()
            }, Options(ct));

            return MapCustomer(reply);
        }, ct);
    }

    [HttpGet("/api/loyalty/tiers")]
    public Task<IActionResult> GetTiers(CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.GetTiersAsync(new Empty(), Options(ct));
            return reply.Items.Select(t => new
            {
                LoyaltyTierId = t.LoyaltyTierId,
                LoyaltyTierCode = t.LoyaltyTierCode,
                LoyaltyTierName = t.LoyaltyTierName,
                RequiredSpend = decimal.TryParse(t.RequiredSpend, out var req) ? req : 0m,
                DiscountPercent = decimal.TryParse(t.DiscountPercent, out var disc) ? disc : 0m
            });
        }, ct);
    }

    [HttpPost("/api/loyalty/earn")]
    public Task<IActionResult> EarnPoints([FromBody] EarnPointsRequestDTO request, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.EarnPointsAsync(new EarnPointsRequest
            {
                CustomerId = request.CustomerId.ToString(),
                BillId = request.BillId.ToString(),
                FinalAmount = request.FinalAmount.ToString("0.##", CultureInfo.InvariantCulture)
            }, Options(ct));

            await PublishLoyaltyUpdateAsync("points_earned", ct);
            return new
            {
                PointsEarned = reply.PointsEarned,
                NewTotalPoints = reply.NewTotalPoints,
                LoyaltyTierName = reply.LoyaltyTierName,
                TierUpgraded = reply.TierUpgraded
            };
        }, ct);
    }

    [HttpPost("/api/loyalty/reserve")]
    public Task<IActionResult> ReservePoints([FromBody] ReservePointsRequestDTO request, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.ReservePointsAsync(new ReservePointsRequest
            {
                CustomerId = request.CustomerId.ToString(),
                BillId = request.BillId.ToString(),
                Points = request.Points
            }, Options(ct));

            await PublishLoyaltyUpdateAsync("points_reserved", ct);
            return new
            {
                PointReservationId = reply.PointReservationId,
                ReservedPoints = reply.ReservedPoints,
                DiscountAmount = decimal.TryParse(reply.DiscountAmount, out var disc) ? disc : 0m,
                RemainingPoints = reply.RemainingPoints
            };
        }, ct);
    }

    [HttpPost("/api/loyalty/commit")]
    public Task<IActionResult> CommitPoints([FromBody] BillPointsRequestDTO request, CancellationToken ct)
    {
        return Execute(async () =>
        {
            await client.CommitPointsAsync(new BillIdRequest
            {
                BillId = request.BillId.ToString()
            }, Options(ct));

            await PublishLoyaltyUpdateAsync("points_committed", ct);
            return new { Message = "Đã xác nhận sử dụng điểm thành công." };
        }, ct);
    }

    [HttpPost("/api/loyalty/cancel")]
    public Task<IActionResult> CancelPoints([FromBody] BillPointsRequestDTO request, CancellationToken ct)
    {
        return Execute(async () =>
        {
            await client.CancelPointsAsync(new BillIdRequest
            {
                BillId = request.BillId.ToString()
            }, Options(ct));

            await PublishLoyaltyUpdateAsync("points_cancelled", ct);
            return new { Message = "Đã hủy giữ điểm." };
        }, ct);
    }

    private async Task PublishLoyaltyUpdateAsync(string action, CancellationToken ct)
    {
        if (staffRealtimePublisher is null || scopeResolver is null)
        {
            return;
        }

        var restaurantId = await scopeResolver.ResolveRestaurantIdAsync(HttpContext, ct);
        if (restaurantId.HasValue)
        {
            await staffRealtimePublisher.PublishCashierAsync(restaurantId.Value.ToString(), "loyalty", action, ct);
        }
    }

    private static object MapCustomer(CustomerInfo info)
    {
        return new
        {
            CustomerId = info.CustomerId,
            NormalizedPhone = info.NormalizedPhone,
            CustomerName = info.CustomerName,
            LoyaltyTierId = info.LoyaltyTierId,
            LoyaltyTierName = info.LoyaltyTierName,
            LoyaltyTierCode = info.LoyaltyTierCode,
            DiscountPercent = decimal.TryParse(info.DiscountPercent, out var disc) ? disc : 0m,
            AvailablePoints = info.AvailablePoints,
            TotalSpent = decimal.TryParse(info.TotalSpent, out var spent) ? spent : 0m
        };
    }
}


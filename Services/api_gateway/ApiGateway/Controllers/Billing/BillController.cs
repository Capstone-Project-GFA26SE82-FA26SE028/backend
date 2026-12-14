using System.Globalization;
using System.Text.Json;
using ApiGateway.DTOs.Billing;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Billing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;
using Shared.Common.Pagination;

namespace ApiGateway.Controllers.Billing;

[ApiController]
[Route("api/bills")]
[RequireBearerToken]
public sealed class BillController(
    BillGrpc.BillGrpcClient client,
    IOptions<BillingClientSettings> settings,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null) : BillingControllerBase(settings)
{
    [HttpPost]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status201Created)]
    public Task<IActionResult> Create(CreateBillDTO body, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.CreateAsync(new CreateBillRequest
            {
                TableSessionId = body.TableSessionId.ToString()
            }, options);
            await PublishBillUpdateAsync(reply, "bill_created", ct);
            return Map(reply);
        }, ct, 201);
    }

    [HttpGet]
    [ProducesResponseType(typeof(ResponseDTO<PagedResult<BillDTO>>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetAll([FromQuery] BillQueryDTO query, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var request = new BillListRequest
            {
                Page = query.Page,
                PageSize = query.PageSize
            };
            if (query.RestaurantId.HasValue)
            {
                request.RestaurantId = query.RestaurantId.Value.ToString();
            }

            if (query.Search is not null)
            {
                request.Search = query.Search;
            }

            var result = await client.GetAllAsync(request, options);
            return new PagedResult<BillDTO>(result.Items.Select(Map).ToArray(), result.TotalCount, result.Page, result.PageSize);
        }, ct);
    }

    [HttpPost("{id:guid}/refresh")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> Refresh(Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.RefreshAsync(new BillIdRequest
            {
                BillId = id.ToString()
            }, options);
            await PublishBillUpdateAsync(reply, "bill_refreshed", ct);
            return Map(reply);
        }, ct);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        return Execute(async options => Map(await client.GetByIdAsync(new BillIdRequest
        {
            BillId = id.ToString()
        }, options)), ct);
    }

    [HttpPost("{id:guid}/voucher")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> ApplyVoucher(Guid id, [FromBody] ApplyVoucherDTO body, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.ApplyVoucherAsync(new ApplyVoucherRequest
            {
                BillId = id.ToString(),
                VoucherCode = body.VoucherCode
            }, options);
            await PublishBillUpdateAsync(reply, "voucher_applied", ct);
            return Map(reply);
        }, ct);
    }

    [HttpDelete("{id:guid}/voucher/{voucherId:guid}")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveVoucher(Guid id, Guid voucherId, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.RemoveVoucherAsync(new RemoveVoucherRequest
            {
                BillId = id.ToString(),
                VoucherId = voucherId.ToString()
            }, options);
            await PublishBillUpdateAsync(reply, "voucher_removed", ct);
            return Map(reply);
        }, ct);
    }

    [HttpGet("{id:guid}/available-promotions")]
    [ProducesResponseType(typeof(ResponseDTO<List<ApplicablePromotionDTO>>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetAvailablePromotions(Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.GetAvailablePromotionsAsync(new BillIdRequest
            {
                BillId = id.ToString()
            }, options);

            return reply.Items.Select(p => new ApplicablePromotionDTO
            {
                PromotionId = Guid.Parse(p.PromotionId),
                PromotionName = p.PromotionName,
                DiscountType = p.DiscountType,
                Type = p.Type,
                DiscountValue = Decimal(p.DiscountValue),
                EstimatedDiscount = Decimal(p.EstimatedDiscount),
                Description = p.Description
            }).ToList();
        }, ct);
    }

    [HttpPost("{id:guid}/customer")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> AssignCustomer(Guid id, [FromBody] AssignCustomerDTO body, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var request = new AssignCustomerRequest
            {
                BillId = id.ToString(),
                CustomerId = body.CustomerId?.ToString() ?? string.Empty
            };
            if (body.PhoneNumber is not null)
            {
                request.PhoneNumber = body.PhoneNumber;
            }

            var reply = await client.AssignCustomerAsync(request, options);
            await PublishBillUpdateAsync(reply, "customer_assigned", ct);

            return Map(reply);
        }, ct);
    }

    [HttpGet("{id:guid}/loyalty")]
    [ProducesResponseType(typeof(ResponseDTO<BillLoyaltyDTO?>), StatusCodes.Status200OK)]
    public Task<IActionResult> GetLoyalty(Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.GetLoyaltyAsync(new BillIdRequest
            {
                BillId = id.ToString()
            }, options);

            if (!reply.HasCustomer || reply.Customer is null)
            {
                return (object?)null;
            }

            return new BillLoyaltyDTO
            {
                CustomerId = Guid.Parse(reply.Customer.CustomerId),
                NormalizedPhone = reply.Customer.NormalizedPhone,
                CustomerName = reply.Customer.CustomerName,
                LoyaltyTierId = Guid.Parse(reply.Customer.LoyaltyTierId),
                LoyaltyTierName = reply.Customer.LoyaltyTierName,
                LoyaltyTierCode = reply.Customer.LoyaltyTierCode,
                DiscountPercent = Decimal(reply.Customer.DiscountPercent),
                AvailablePoints = reply.Customer.AvailablePoints,
                TotalSpent = Decimal(reply.Customer.TotalSpent),
                MoneyPerRedeemedPoint = Decimal(reply.Customer.MoneyPerRedeemedPoint)
            };
        }, ct);
    }

    [HttpPost("{id:guid}/loyalty/redeem")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> RedeemPoints(Guid id, [FromBody] RedeemBillPointsDTO body, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.RedeemPointsAsync(new RedeemBillPointsRequest
            {
                BillId = id.ToString(),
                Points = body.Points
            }, options);
            await PublishBillUpdateAsync(reply, "loyalty_points_redeemed", ct);
            return Map(reply);
        }, ct);
    }

    [HttpDelete("{id:guid}/loyalty/redeem")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveRedeemedPoints(Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.RemoveRedeemedPointsAsync(new BillIdRequest
            {
                BillId = id.ToString()
            }, options);
            await PublishBillUpdateAsync(reply, "loyalty_points_removed", ct);
            return Map(reply);
        }, ct);
    }

    [HttpPost("{id:guid}/loyalty/tier-discount")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> ApplyTierDiscount(Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.ApplyTierDiscountAsync(new BillIdRequest
            {
                BillId = id.ToString()
            }, options);
            await PublishBillUpdateAsync(reply, "loyalty_tier_applied", ct);
            return Map(reply);
        }, ct);
    }

    [HttpDelete("{id:guid}/loyalty/tier-discount")]
    [ProducesResponseType(typeof(ResponseDTO<BillDTO>), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveTierDiscount(Guid id, CancellationToken ct)
    {
        return Execute(async options =>
        {
            var reply = await client.RemoveTierDiscountAsync(new BillIdRequest
            {
                BillId = id.ToString()
            }, options);
            await PublishBillUpdateAsync(reply, "loyalty_tier_removed", ct);
            return Map(reply);
        }, ct);
    }

    private Task PublishBillUpdateAsync(BillInfo value, string action, CancellationToken ct)
    {
        return staffRealtimePublisher.PublishCashierAsync(
            value.RestaurantId,
            "billing",
            action,
            ct,
            billId: CashierRealtimeExtensions.ParseGuidOrNull(value.BillId));
    }

    private static decimal Decimal(string value)
    {
        return decimal.Parse(value, CultureInfo.InvariantCulture);
    }

    internal static BillDTO Map(BillInfo source)
    {
        return new BillDTO
        {
            BillId = Guid.Parse(source.BillId),
            RestaurantId = Guid.Parse(source.RestaurantId),
            CustomerRef = source.HasCustomerRef && Guid.TryParse(source.CustomerRef, out var cId) ? cId : null,
            BillNumber = source.BillNumber,
            Status = source.Status,
            Currency = source.Currency,
            SubTotal = Decimal(source.SubTotal),
            DiscountAmount = Decimal(source.DiscountAmount),
            VatRateSnapshot = Decimal(source.VatRateSnapshot),
            ServiceRateSnapshot = Decimal(source.ServiceRateSnapshot),
            VatAmount = Decimal(source.VatAmount),
            ServiceAmount = Decimal(source.ServiceAmount),
            TotalAmount = Decimal(source.TotalAmount),
            AmountPaid = source.HasAmountPaid ? Decimal(source.AmountPaid) : source.Status == "Paid" ? Decimal(source.TotalAmount) : 0,
            RemainingAmount = source.HasRemainingAmount ? Decimal(source.RemainingAmount) : source.Status == "Paid" ? 0 : Decimal(source.TotalAmount),
            RoundingAdjustment = Decimal(source.RoundingAdjustment),
            Version = source.Version,
            HasCompleteCogs = source.HasCompleteCogs,
            SourceStatus = source.SourceStatus,
            Warnings = source.Warnings.ToList(),
            Adjustments = source.Adjustments.Select(adj => new BillAdjustmentDTO
            {
                BillAdjustmentId = Guid.Parse(adj.BillAdjustmentId),
                BillId = Guid.Parse(adj.BillId),
                VoucherId = adj.HasVoucherId ? Guid.Parse(adj.VoucherId) : null,
                PromotionId = adj.HasPromotionId ? Guid.Parse(adj.PromotionId) : null,
                Type = adj.Type,
                Amount = Decimal(adj.Amount),
                RuleSnapshot = adj.RuleSnapshot,
                ActorUserRef = adj.HasActorUserRef ? Guid.Parse(adj.ActorUserRef) : null,
                Reason = adj.HasReason ? adj.Reason : null
            }).ToList(),
            Items = source.Items.Select(line => new BillLineDTO
            {
                BillLineId = Guid.Parse(line.BillLineId),
                OrderItemRef = Guid.Parse(line.OrderItemRef),
                TableSessionRef = Guid.Parse(line.TableSessionRef),
                OriginalTableRef = Guid.Parse(line.OriginalTableRef),
                ComboGroupRef = line.HasComboGroupRef ? Guid.Parse(line.ComboGroupRef) : null,
                Item = JsonSerializer.Deserialize<BillItemSnapshot>(line.ItemSnapshotJson) ?? new BillItemSnapshot(),
                Quantity = Decimal(line.Quantity),
                UnitPriceSnapshot = Decimal(line.UnitPriceSnapshot),
                CogsSnapshot = line.HasCogsSnapshot ? Decimal(line.CogsSnapshot) : null,
                LineTotal = Decimal(line.LineTotal)
            }).ToList()
        };
    }
}

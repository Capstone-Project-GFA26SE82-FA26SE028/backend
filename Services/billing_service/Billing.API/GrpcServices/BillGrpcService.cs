using System.Globalization;
using System.Text.Json;
using Backend.Contracts.Billing;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Grpc.Core;

namespace Billing.API.GrpcServices;

public sealed class BillGrpcService(IBillService service, IVoucherService voucherService, IPromotionService promotionService) : BillGrpc.BillGrpcBase
{
    public override async Task<BillInfo> Create(CreateBillRequest request, ServerCallContext context)
    {
        return Map(await service.Create(Id(request.TableSessionId), context.CancellationToken));
    }

    public override async Task<BillInfo> GetById(BillIdRequest request, ServerCallContext context)
    {
        return Map(await service.GetById(Id(request.BillId), context.CancellationToken));
    }

    public override async Task<BillInfo> Refresh(BillIdRequest request, ServerCallContext context)
    {
        return Map(await service.Refresh(Id(request.BillId), context.CancellationToken));
    }

    public override async Task<BillInfo> ApplyVoucher(ApplyVoucherRequest request, ServerCallContext context)
    {
        return Map(await voucherService.ApplyVoucher(Id(request.BillId), request.VoucherCode, context.CancellationToken));
    }

    public override async Task<BillInfo> RemoveVoucher(RemoveVoucherRequest request, ServerCallContext context)
    {
        return Map(await voucherService.RemoveVoucher(Id(request.BillId), Id(request.VoucherId), context.CancellationToken));
    }

    public override async Task<ApplicablePromotionListReply> GetAvailablePromotions(BillIdRequest request, ServerCallContext context)
    {
        var promos = await promotionService.GetAvailableForBill(Id(request.BillId), context.CancellationToken);
        var reply = new ApplicablePromotionListReply();
        reply.Items.AddRange(promos.Select(p => new ApplicablePromotionInfo
        {
            PromotionId = p.PromotionId.ToString(),
            PromotionName = p.PromotionName,
            DiscountType = p.DiscountType,
            Type = p.Type,
            DiscountValue = Decimal(p.DiscountValue),
            EstimatedDiscount = Decimal(p.EstimatedDiscount),
            Description = p.Description
        }));
        return reply;
    }

    public override async Task<BillInfo> AssignCustomer(AssignCustomerRequest request, ServerCallContext context)
    {
        return Map(await service.AssignCustomer(Id(request.BillId),
            request.CustomerId.Length > 0 ? Id(request.CustomerId) : null,
            request.HasPhoneNumber ? request.PhoneNumber : null, context.CancellationToken));
    }

    public override async Task<BillLoyaltyReply> GetLoyalty(BillIdRequest request, ServerCallContext context)
    {
        var customer = await service.GetLoyalty(Id(request.BillId), context.CancellationToken);
        if (customer is null)
        {
            return new BillLoyaltyReply { HasCustomer = false };
        }

        return new BillLoyaltyReply
        {
            HasCustomer = true,
            Customer = new BillLoyaltyCustomerInfo
            {
                CustomerId = customer.CustomerId.ToString(),
                NormalizedPhone = customer.NormalizedPhone,
                CustomerName = customer.CustomerName,
                LoyaltyTierId = customer.LoyaltyTierId.ToString(),
                LoyaltyTierName = customer.LoyaltyTierName,
                LoyaltyTierCode = customer.LoyaltyTierCode,
                DiscountPercent = Decimal(customer.DiscountPercent),
                AvailablePoints = customer.AvailablePoints,
                TotalSpent = Decimal(customer.TotalSpent),
                MoneyPerRedeemedPoint = Decimal(customer.MoneyPerRedeemedPoint)
            }
        };
    }

    public override async Task<BillInfo> RedeemPoints(RedeemBillPointsRequest request, ServerCallContext context)
    {
        return Map(await service.RedeemPoints(Id(request.BillId), request.Points, context.CancellationToken));
    }

    public override async Task<BillInfo> RemoveRedeemedPoints(BillIdRequest request, ServerCallContext context)
    {
        return Map(await service.RemoveRedeemedPoints(Id(request.BillId), context.CancellationToken));
    }

    public override async Task<BillInfo> ApplyTierDiscount(BillIdRequest request, ServerCallContext context)
    {
        return Map(await service.ApplyTierDiscount(Id(request.BillId), context.CancellationToken));
    }

    public override async Task<BillInfo> RemoveTierDiscount(BillIdRequest request, ServerCallContext context)
    {
        return Map(await service.RemoveTierDiscount(Id(request.BillId), context.CancellationToken));
    }

    public override async Task<BillPage> GetAll(BillListRequest request, ServerCallContext context)
    {
        var result = await service.GetAll(new BillQueryDTO
        {
            RestaurantId = request.HasRestaurantId ? Id(request.RestaurantId) : null,
            Search = request.HasSearch ? request.Search : null,
            Page = request.Page,
            PageSize = request.PageSize
        }, context.CancellationToken);
        var page = new BillPage
        {
            TotalCount = result.TotalCount,
            Page = result.Page,
            PageSize = result.PageSize
        };
        page.Items.AddRange(result.Items.Select(Map));
        return page;
    }

    private static Guid Id(string value)
    {
        if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Yêu cầu ID hợp lệ."));
        }

        return id;
    }

    private static string Decimal(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static BillAdjustmentInfo MapAdjustment(BillAdjustmentDTO adjustment)
    {
        var result = new BillAdjustmentInfo
        {
            BillAdjustmentId = adjustment.BillAdjustmentId.ToString(),
            BillId = adjustment.BillId.ToString(),
            Type = adjustment.Type,
            Amount = Decimal(adjustment.Amount),
            RuleSnapshot = adjustment.RuleSnapshot ?? string.Empty
        };
        if (adjustment.VoucherId.HasValue)
        {
            result.VoucherId = adjustment.VoucherId.Value.ToString();
        }

        if (adjustment.PromotionId.HasValue)
        {
            result.PromotionId = adjustment.PromotionId.Value.ToString();
        }

        if (adjustment.ActorUserRef.HasValue)
        {
            result.ActorUserRef = adjustment.ActorUserRef.Value.ToString();
        }

        if (adjustment.Reason is not null)
        {
            result.Reason = adjustment.Reason;
        }

        return result;
    }

    private static BillInfo Map(BillDTO source)
    {
        return Map(source, includeCost: true);
    }

    internal static BillInfo Map(BillDTO source, bool includeCost)
    {
        var result = new BillInfo
        {
            BillId = source.BillId.ToString(),
            RestaurantId = source.RestaurantId.ToString(),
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
            AmountPaid = Decimal(source.AmountPaid),
            RemainingAmount = Decimal(source.RemainingAmount),
            RoundingAdjustment = Decimal(source.RoundingAdjustment),
            Version = source.Version,
            HasCompleteCogs = includeCost && source.HasCompleteCogs,
            SourceStatus = source.SourceStatus
        };
        if (source.CustomerRef.HasValue)
        {
            result.CustomerRef = source.CustomerRef.Value.ToString();
        }
        result.Warnings.AddRange(source.Warnings);
        result.Adjustments.AddRange(source.Adjustments.Select(MapAdjustment));
        result.Items.AddRange(source.Items.Select(line =>
        {
            var item = new BillLineInfo
            {
                BillLineId = line.BillLineId.ToString(),
                OrderItemRef = line.OrderItemRef.ToString(),
                TableSessionRef = line.TableSessionRef.ToString(),
                OriginalTableRef = line.OriginalTableRef.ToString(),
                ItemSnapshotJson = JsonSerializer.Serialize(line.Item),
                Quantity = Decimal(line.Quantity),
                UnitPriceSnapshot = Decimal(line.UnitPriceSnapshot),
                LineTotal = Decimal(line.LineTotal)
            };
            if (line.ComboGroupRef.HasValue)
            {
                item.ComboGroupRef = line.ComboGroupRef.Value.ToString();
            }

            if (includeCost && line.CogsSnapshot.HasValue)
            {
                item.CogsSnapshot = Decimal(line.CogsSnapshot.Value);
            }

            return item;
        }));
        return result;
    }
}

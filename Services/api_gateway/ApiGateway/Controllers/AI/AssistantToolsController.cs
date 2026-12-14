using System.Globalization;
using ApiGateway.DTOs.AI;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.AI;
using Backend.Contracts.Billing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;

namespace ApiGateway.Controllers.AI;

[ApiController]
[Route("api/ai")]
[RequireBearerToken]
public sealed class AssistantToolsController(
    AssistantToolsGrpc.AssistantToolsGrpcClient aiTools,
    RestaurantReportGrpc.RestaurantReportGrpcClient reports,
    IOptions<AIClientSettings> settings) : AssistantControllerBase(settings)
{
    [HttpPost("dishes/generate-description")]
    public Task<IActionResult> GenerateDishDescription(DishDescriptionRequestDTO body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Request.Headers.Authorization.ToString()))
        {
            return Task.FromResult<IActionResult>(Unauthorized(new ResponseDTO("Vui lòng đăng nhập để sử dụng công cụ AI tạo mô tả món.", 401)));
        }

        return Execute(async options =>
        {
            var request = new DishDescriptionRequest
            {
                ItemName = body.ItemName,
                CategoryName = body.CategoryName ?? string.Empty
            };
            request.Ingredients.AddRange(body.Ingredients.Where(item => !string.IsNullOrWhiteSpace(item)));
            if (!string.IsNullOrWhiteSpace(body.Notes))
            {
                request.Notes = body.Notes;
            }

            var reply = await aiTools.GenerateDishDescriptionAsync(request, options);
            return new DishDescriptionResponseDTO(
                reply.Description,
                reply.ShortTag,
                reply.GeneratedByAi,
                DateTimeOffset.Parse(reply.EvaluatedAt, CultureInfo.InvariantCulture));
        }, ct);
    }

    [HttpPost("restaurants/{restaurantId:guid}/reports/insights")]
    public Task<IActionResult> AnalyzeReport(Guid restaurantId, ReportInsightsRequestDTO body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Request.Headers.Authorization.ToString()))
        {
            return Task.FromResult<IActionResult>(Unauthorized(new ResponseDTO("Vui lòng đăng nhập để xem phân tích báo cáo AI.", 401)));
        }

        return Execute(async options =>
        {
            var periodQuery = new ReportPeriodRequest
            {
                RestaurantId = restaurantId.ToString(),
                From = body.From,
                To = body.To,
                GroupBy = "hour",
                Channel = string.IsNullOrWhiteSpace(body.Channel) ? "all" : body.Channel,
                MethodCode = string.IsNullOrWhiteSpace(body.MethodCode) ? "all" : body.MethodCode,
                Shift = string.IsNullOrWhiteSpace(body.Shift) ? "all" : body.Shift
            };

            var salesTask = reports.GetSalesAsync(periodQuery, options).ResponseAsync;
            var dishesTask = reports.GetDishesAsync(new DishReportRequest
            {
                RestaurantId = restaurantId.ToString(),
                Query = periodQuery
            }, options).ResponseAsync;
            await Task.WhenAll(salesTask, dishesTask);

            var sales = salesTask.Result;
            var dishes = dishesTask.Result;

            var hourlyOrders = new int[24];
            var hourlyRevenue = new decimal[24];
            foreach (var group in sales.Groups)
            {
                if (!DateTimeOffset.TryParse(group.Key, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localStart))
                {
                    continue;
                }

                var hour = localStart.Hour;
                hourlyOrders[hour] += group.Totals.PaidOrders.KnownCount;
                hourlyRevenue[hour] += ParseDecimal(group.Totals.NetCollections.KnownAmount);
            }

            var totalOrders = sales.Totals.PaidOrders.KnownCount;
            var totalRevenue = ParseDecimal(sales.Totals.NetCollections.KnownAmount);
            var dineInRevenue = ChannelRevenue(sales.Channels, "DineIn");
            var takeawayRevenue = ChannelRevenue(sales.Channels, "Takeaway");

            var maxOrders = hourlyOrders.Max();
            var peakThreshold = maxOrders > 0 ? Math.Max(1, (int)Math.Ceiling(maxOrders * 0.75)) : int.MaxValue;
            var hourlySlots = Enumerable.Range(0, 24)
                .Select(hour =>
                {
                    var label = $"{hour:00}:00 - {(hour + 1) % 24:00}:00";
                    var share = totalOrders > 0
                        ? Math.Round(hourlyOrders[hour] * 100m / totalOrders, 1)
                        : 0m;
                    return new HourlyTrafficSlotDTO(
                        hour,
                        label,
                        hourlyOrders[hour],
                        hourlyRevenue[hour],
                        share,
                        hourlyOrders[hour] >= peakThreshold);
                })
                .ToArray();

            var topDishes = dishes.Items
                .Take(8)
                .Select(item => new TopDishInsightDTO(
                    Guid.Parse(item.ItemId),
                    item.Names.FirstOrDefault() ?? "Món ăn",
                    ParseDecimal(item.KnownQuantity),
                    ParseDecimal(item.NetSales.KnownAmount),
                    item.GrossProfit.HasAmount ? ParseDecimal(item.GrossProfit.Amount) : null))
                .ToArray();

            var aiRequest = new ReportInsightsRequest
            {
                RestaurantId = restaurantId.ToString(),
                FromLocal = sales.Period.FromLocal,
                ToLocal = sales.Period.ToLocal,
                TotalRevenue = totalRevenue.ToString(CultureInfo.InvariantCulture),
                TotalOrders = totalOrders,
                DineInRevenue = dineInRevenue.ToString(CultureInfo.InvariantCulture),
                TakeawayRevenue = takeawayRevenue.ToString(CultureInfo.InvariantCulture)
            };
            aiRequest.HourlyTraffic.AddRange(hourlySlots
                .Where(slot => slot.PaidOrders > 0 || slot.NetRevenue > 0)
                .Select(slot => new HourlyTrafficMetric
                {
                    Hour = slot.Hour,
                    Label = slot.Label,
                    PaidOrders = slot.PaidOrders,
                    NetRevenue = slot.NetRevenue.ToString(CultureInfo.InvariantCulture)
                }));
            aiRequest.TopDishes.AddRange(topDishes.Select(dish =>
            {
                var metric = new TopDishMetric
                {
                    ItemName = dish.ItemName,
                    Quantity = dish.Quantity.ToString(CultureInfo.InvariantCulture),
                    NetSales = dish.NetSales.ToString(CultureInfo.InvariantCulture)
                };
                if (dish.GrossProfit.HasValue)
                {
                    metric.GrossProfit = dish.GrossProfit.Value.ToString(CultureInfo.InvariantCulture);
                }

                return metric;
            }));

            var aiReply = await aiTools.AnalyzeReportAsync(aiRequest, options);
            return new ReportInsightsResponseDTO(
                sales.Period.FromLocal,
                sales.Period.ToLocal,
                totalRevenue,
                totalOrders,
                dineInRevenue,
                takeawayRevenue,
                aiReply.Summary,
                aiReply.PeakHoursSummary,
                aiReply.Highlights.ToArray(),
                aiReply.Recommendations.ToArray(),
                hourlySlots,
                topDishes,
                aiReply.GeneratedByAi,
                DateTimeOffset.Parse(aiReply.EvaluatedAt, CultureInfo.InvariantCulture));
        }, ct);
    }

    private static decimal ChannelRevenue(IEnumerable<SalesReportGroupInfo> channels, string key)
    {
        var found = channels.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
        return found is null ? 0m : ParseDecimal(found.Totals.NetCollections.KnownAmount);
    }

    private static decimal ParseDecimal(string value)
    {
        return decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;
    }
}

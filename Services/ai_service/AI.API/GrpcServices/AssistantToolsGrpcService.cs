using System.Globalization;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using Backend.Contracts.AI;
using Grpc.Core;

namespace AI.API.GrpcServices;

public sealed class AssistantToolsGrpcService(IAssistantToolsService service) : AssistantToolsGrpc.AssistantToolsGrpcBase
{
    public override async Task<DishDescriptionReply> GenerateDishDescription(DishDescriptionRequest request, ServerCallContext context)
    {
        var result = await service.GenerateDishDescription(
            new DishDescriptionRequestDTO(
                request.ItemName,
                request.CategoryName,
                request.Ingredients.ToArray(),
                request.HasNotes ? request.Notes : null),
            AIInterceptor.Cancellation(context));

        return new DishDescriptionReply
        {
            Description = result.Description,
            ShortTag = result.ShortTag,
            GeneratedByAi = result.GeneratedByAi,
            EvaluatedAt = result.EvaluatedAt.ToString("O")
        };
    }

    public override async Task<ReportInsightsReply> AnalyzeReport(ReportInsightsRequest request, ServerCallContext context)
    {
        var restaurantId = Guid.TryParse(request.RestaurantId, out var parsed) ? parsed : Guid.Empty;
        var dto = new ReportInsightsRequestDTO(
            restaurantId,
            request.FromLocal,
            request.ToLocal,
            ParseDecimal(request.TotalRevenue),
            request.TotalOrders,
            ParseDecimal(request.DineInRevenue),
            ParseDecimal(request.TakeawayRevenue),
            request.HourlyTraffic.Select(slot => new HourlyTrafficMetricDTO(
                slot.Hour,
                slot.Label,
                slot.PaidOrders,
                ParseDecimal(slot.NetRevenue))).ToArray(),
            request.TopDishes.Select(dish => new TopDishMetricDTO(
                dish.ItemName,
                ParseDecimal(dish.Quantity),
                ParseDecimal(dish.NetSales),
                dish.HasGrossProfit ? ParseDecimal(dish.GrossProfit) : null)).ToArray());

        var result = await service.AnalyzeReport(dto, AIInterceptor.Cancellation(context));
        var reply = new ReportInsightsReply
        {
            Summary = result.Summary,
            PeakHoursSummary = result.PeakHoursSummary,
            GeneratedByAi = result.GeneratedByAi,
            EvaluatedAt = result.EvaluatedAt.ToString("O")
        };
        reply.Highlights.AddRange(result.Highlights);
        reply.Recommendations.AddRange(result.Recommendations);
        return reply;
    }

    private static decimal ParseDecimal(string value)
    {
        return decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;
    }
}

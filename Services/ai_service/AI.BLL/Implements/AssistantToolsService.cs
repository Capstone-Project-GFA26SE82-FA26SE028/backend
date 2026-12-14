using System.Globalization;
using AI.BLL.Interfaces;
using AI.Common.DTOs;
using AI.Common.Exceptions;
using AI.Common.Text;

namespace AI.BLL.Implements;

public sealed class AssistantToolsService(
    TimeProvider clock,
    IAssistantToolsModelClient? modelClient = null) : IAssistantToolsService
{
    public async Task<DishDescriptionResponseDTO> GenerateDishDescription(DishDescriptionRequestDTO request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ItemName) || request.ItemName.Trim().Length is < 2 or > 150)
        {
            throw new AIException(400, "Tên món ăn là bắt buộc và từ 2 đến 150 ký tự.");
        }

        if (request.Ingredients is null || request.Ingredients.Count > 20)
        {
            throw new AIException(400, "Danh sách nguyên liệu tối đa 20 mục.");
        }

        var normalized = new DishDescriptionRequestDTO(
            request.ItemName.Trim(),
            string.IsNullOrWhiteSpace(request.CategoryName) ? "Món ăn" : request.CategoryName.Trim(),
            request.Ingredients
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToArray(),
            string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim());

        if (modelClient is not null)
        {
            var generated = await modelClient.GenerateDishDescriptionAsync(normalized, ct);
            if (generated is not null
                && !string.IsNullOrWhiteSpace(generated.Value.Description)
                && VietnameseTextGuard.IsVietnameseText(generated.Value.Description))
            {
                var description = TrimToLength(generated.Value.Description, 320);
                var shortTag = !string.IsNullOrWhiteSpace(generated.Value.ShortTag)
                    && VietnameseTextGuard.IsVietnameseTag(generated.Value.ShortTag)
                    ? TrimToLength(generated.Value.ShortTag, 40)
                    : BuildFallbackTag(normalized.CategoryName);
                return new DishDescriptionResponseDTO(description, shortTag, true, clock.GetUtcNow());
            }
        }

        return new DishDescriptionResponseDTO(
            BuildFallbackDescription(normalized),
            BuildFallbackTag(normalized.CategoryName),
            false,
            clock.GetUtcNow());
    }

    public async Task<ReportInsightsResponseDTO> AnalyzeReport(ReportInsightsRequestDTO request, CancellationToken ct)
    {
        if (request is null || request.RestaurantId == Guid.Empty)
        {
            throw new AIException(400, "Yêu cầu mã nhà hàng hợp lệ để phân tích báo cáo.");
        }

        if (modelClient is not null)
        {
            var generated = await modelClient.AnalyzeReportAsync(request, ct);
            if (generated is not null
                && !string.IsNullOrWhiteSpace(generated.Value.Summary)
                && VietnameseTextGuard.IsVietnameseText(generated.Value.Summary))
            {
                var highlights = generated.Value.Highlights
                    .Where(item => !string.IsNullOrWhiteSpace(item) && VietnameseTextGuard.IsVietnameseText(item))
                    .Select(item => item.Trim())
                    .Take(5)
                    .ToArray();
                var recommendations = generated.Value.Recommendations
                    .Where(item => !string.IsNullOrWhiteSpace(item) && VietnameseTextGuard.IsVietnameseText(item))
                    .Select(item => item.Trim())
                    .Take(5)
                    .ToArray();
                if (highlights.Length > 0)
                {
                    var fallback = recommendations.Length == 0 ? BuildFallbackReportInsights(request) : null;
                    var peakSummary = !string.IsNullOrWhiteSpace(generated.Value.PeakHoursSummary)
                        && VietnameseTextGuard.IsVietnameseText(generated.Value.PeakHoursSummary)
                        ? generated.Value.PeakHoursSummary.Trim()
                        : BuildFallbackPeakSummary(request);
                    return new ReportInsightsResponseDTO(
                        generated.Value.Summary.Trim(),
                        peakSummary,
                        highlights,
                        recommendations.Length > 0 ? recommendations : fallback!.Recommendations,
                        true,
                        clock.GetUtcNow());
                }
            }
        }

        return BuildFallbackReportInsights(request);
    }

    private static string BuildFallbackDescription(DishDescriptionRequestDTO request)
    {
        if (request.Ingredients.Count > 0)
        {
            var ingList = string.Join(", ", request.Ingredients.Take(5));
            return $"{request.ItemName} thuộc nhóm {request.CategoryName}, được chế biến tươi mới từ {ingList}, mang lại hương vị hài hòa và đậm đà cho thực khách.";
        }

        return $"{request.ItemName} thuộc nhóm {request.CategoryName}, được chế biến tỉ mỉ theo công thức riêng của nhà hàng, thích hợp thưởng thức tại bàn hoặc mang về.";
    }

    private static string BuildFallbackTag(string categoryName)
    {
        return categoryName.Length <= 32 ? categoryName : categoryName[..32];
    }

    private static string BuildFallbackPeakSummary(ReportInsightsRequestDTO request)
    {
        var active = request.HourlyTraffic
            .Where(slot => slot.PaidOrders > 0 || slot.NetRevenue > 0)
            .OrderByDescending(slot => slot.PaidOrders)
            .ThenByDescending(slot => slot.NetRevenue)
            .Take(2)
            .ToArray();

        if (active.Length == 0)
        {
            return "Chưa phát sinh đơn thanh toán trong kỳ để xác định khung giờ cao điểm.";
        }

        var labels = string.Join(" và ", active.Select(slot => $"{slot.Label} ({slot.PaidOrders} đơn)"));
        return $"Khung giờ đông khách nhất là {labels}.";
    }

    private ReportInsightsResponseDTO BuildFallbackReportInsights(ReportInsightsRequestDTO request)
    {
        var vi = CultureInfo.GetCultureInfo("vi-VN");
        var peakSummary = BuildFallbackPeakSummary(request);
        var highlights = new List<string>
        {
            $"Tổng doanh thu ròng đạt {request.TotalRevenue.ToString("#,0", vi)}₫ từ {request.TotalOrders} đơn đã thanh toán."
        };

        if (request.TotalRevenue > 0)
        {
            var dineInPct = Math.Round(request.DineInRevenue * 100m / request.TotalRevenue, 1);
            var takeawayPct = Math.Round(request.TakeawayRevenue * 100m / request.TotalRevenue, 1);
            highlights.Add($"Tỷ trọng doanh thu: Ăn tại bàn {dineInPct}% ({request.DineInRevenue.ToString("#,0", vi)}₫) — Mang đi {takeawayPct}% ({request.TakeawayRevenue.ToString("#,0", vi)}₫).");
        }

        var topDish = request.TopDishes.FirstOrDefault();
        if (topDish is not null)
        {
            highlights.Add($"Món dẫn đầu doanh số là {topDish.ItemName} với {topDish.Quantity:0.##} phần ({topDish.NetSales.ToString("#,0", vi)}₫).");
        }

        var recommendations = new List<string>();
        var busiest = request.HourlyTraffic.OrderByDescending(slot => slot.PaidOrders).FirstOrDefault(slot => slot.PaidOrders > 0);
        if (busiest is not null)
        {
            recommendations.Add($"Tăng cường sơ chế trước 30 phút và phân công thêm đầu bếp ở khung giờ {busiest.Label} để giảm thời gian ra món.");
        }

        if (topDish is not null)
        {
            recommendations.Add($"Ưu tiên dự trữ nguyên liệu cho {topDish.ItemName} và tạo combo kèm đồ uống để tăng giá trị hóa đơn trung bình.");
        }

        if (request.TotalRevenue > 0 && request.TakeawayRevenue < request.DineInRevenue * 0.25m)
        {
            recommendations.Add("Tỷ trọng đơn mang đi còn thấp, nên đẩy khuyến mãi combo đặt online vào khung giờ trưa để tối ưu công suất bếp.");
        }

        if (recommendations.Count == 0)
        {
            recommendations.Add("Tiếp tục theo dõi số liệu khung giờ và top món bán chạy để tối ưu nhân sự bếp và thực đơn.");
        }

        var summary = request.TotalOrders > 0
            ? $"Trong giai đoạn {request.FromLocal} đến {request.ToLocal}, nhà hàng ghi nhận {request.TotalOrders} đơn thanh toán với doanh thu {request.TotalRevenue.ToString("#,0", vi)}₫. {peakSummary}"
            : $"Trong giai đoạn {request.FromLocal} đến {request.ToLocal}, chưa ghi nhận đơn hàng đã thanh toán.";

        return new ReportInsightsResponseDTO(summary, peakSummary, highlights, recommendations, false, clock.GetUtcNow());
    }

    private static string TrimToLength(string value, int maxLength)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength].TrimEnd();
    }
}

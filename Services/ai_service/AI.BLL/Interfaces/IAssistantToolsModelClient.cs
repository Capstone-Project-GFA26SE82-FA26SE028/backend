using AI.Common.DTOs;

namespace AI.BLL.Interfaces;

public interface IAssistantToolsModelClient
{
    Task<(string Description, string ShortTag)?> GenerateDishDescriptionAsync(DishDescriptionRequestDTO request, CancellationToken ct);

    Task<(string Summary, string PeakHoursSummary, IReadOnlyList<string> Highlights, IReadOnlyList<string> Recommendations)?> AnalyzeReportAsync(
        ReportInsightsRequestDTO request,
        CancellationToken ct);
}

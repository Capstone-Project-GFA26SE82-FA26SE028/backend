using AI.Common.DTOs;

namespace AI.BLL.Interfaces;

public interface IAssistantToolsService
{
    Task<DishDescriptionResponseDTO> GenerateDishDescription(DishDescriptionRequestDTO request, CancellationToken ct);

    Task<ReportInsightsResponseDTO> AnalyzeReport(ReportInsightsRequestDTO request, CancellationToken ct);
}

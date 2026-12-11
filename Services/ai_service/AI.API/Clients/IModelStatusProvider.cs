using AI.Common.DTOs;

namespace AI.API.Clients;

public interface IModelStatusProvider
{
    Task<ModelStatusDTO> GetStatusAsync(CancellationToken ct);
}

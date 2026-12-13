namespace Ordering.BLL.Interfaces;

public interface ISplitBalanceClient
{
    Task<Dictionary<Guid, int>> GetAsync(Guid sessionId, bool includeReserved, CancellationToken ct);
}

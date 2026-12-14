namespace Customer.BLL.Interfaces;

public interface IGuestCustomerScopeClient
{
    Task<Guid> Resolve(Guid sessionId, string phone, CancellationToken ct);
}

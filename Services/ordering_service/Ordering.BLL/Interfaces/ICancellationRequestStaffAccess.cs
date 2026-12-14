namespace Ordering.BLL.Interfaces;

public interface ICancellationRequestStaffAccess
{
    Task RequireAsync(CancellationToken ct);
    Task RequireActivityReadAsync(CancellationToken ct);
    Task<Guid> RequireReturnStaffAsync(Guid sessionId, CancellationToken ct);
}

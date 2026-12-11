namespace Ordering.BLL.Interfaces;

public interface ICheckoutAccess
{
    Task RequireAsync(Guid sessionId, string guestToken, bool write, CancellationToken ct);

    async Task<Guid> RequireActorAsync(Guid sessionId, bool write, CancellationToken ct)
    {
        await RequireAsync(sessionId, string.Empty, write, ct);
        return Guid.Empty;
    }
}

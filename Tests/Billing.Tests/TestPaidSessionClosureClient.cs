using Billing.BLL.Interfaces;

namespace Billing.Tests;

internal sealed class TestPaidSessionClosureClient : IPaidSessionClosureClient
{
    public List<(Guid RestaurantId, Guid SessionId)> Calls { get; } = [];

    public Task TryCloseAsync(Guid restaurantId, Guid sessionId, CancellationToken ct)
    {
        Calls.Add((restaurantId, sessionId));
        return Task.CompletedTask;
    }
}

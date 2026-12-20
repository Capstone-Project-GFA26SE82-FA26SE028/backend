using Billing.BLL.Interfaces;
using Billing.DAL.Interfaces;
using Microsoft.Extensions.Logging;

namespace Billing.BLL.Implements;

public sealed class LoyaltySettlementService(
    ILoyaltySettlementRepository repository,
    ICustomerLoyaltyClient customer,
    TimeProvider clock,
    ILogger<LoyaltySettlementService> logger,
    ILoyaltyRealtimeDispatcher? realtimeDispatcher = null) : ILoyaltySettlementService
{
    public async Task ProcessPending(CancellationToken ct)
    {
        foreach (var item in await repository.GetPendingAsync(clock.GetUtcNow().UtcDateTime, ct))
        {
            ct.ThrowIfCancellationRequested();
            var token = Guid.NewGuid();
            if (!await repository.TryClaimAsync(item.BillId, token, clock.GetUtcNow().UtcDateTime, ct))
            {
                continue;
            }

            string? error = null;
            try
            {
                await customer.CompleteSettlementAsync(item.RestaurantId, item.CustomerId, item.BillId, item.EligibleAmount, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception failure)
            {
                error = failure.GetType().Name;
                logger.LogWarning("Loyalty settlement pending for bill {BillId}; attempt {Attempt}; error {ErrorCode}.", item.BillId, item.Attempts + 1, error);
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var retryAt = now.AddSeconds(Math.Min(900, 30 * Math.Pow(2, Math.Min(item.Attempts, 5))));
            await repository.FinishAsync(item.BillId, token, now, retryAt, error, ct);
            if (error is null && realtimeDispatcher is not null)
            {
                await realtimeDispatcher.DispatchPointsSettledAsync(item.RestaurantId, item.CustomerId, item.BillId, ct);
            }
        }
    }
}

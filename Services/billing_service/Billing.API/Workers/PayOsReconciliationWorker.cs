using Billing.BLL.Interfaces;
using Billing.Common.Settings;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.RestaurantIsolation;
using Microsoft.Extensions.Options;

namespace Billing.API.Workers;

public sealed class PayOsReconciliationWorker(IServiceScopeFactory scopes, IOptionsMonitor<PayOsSettings> settings,
    ILogger<PayOsReconciliationWorker> logger, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var offsets = new Dictionary<Guid, int>();
        var collectionOffsets = new Dictionary<Guid, int>();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var discovery = scopes.CreateScope();
                var db = discovery.ServiceProvider.GetRequiredService<BillingDbContext>();
                var restaurantIds = await db.Bills.IgnoreQueryFilters()
                    .Select(bill => bill.RestaurantId).Distinct().ToListAsync(stoppingToken);
                foreach (var restaurantId in restaurantIds)
                {
                    using var scope = scopes.CreateScope();
                    scope.ServiceProvider.GetRequiredService<RestaurantDataScope>().Select(restaurantId);
                    if (!scope.ServiceProvider.GetRequiredService<IPayOsClient>().IsConfigured)
                    {
                        continue;
                    }

                    var repository = scope.ServiceProvider.GetRequiredService<IPaymentRepository>();
                    var offset = offsets.GetValueOrDefault(restaurantId);
                    var paidSince = clock.GetUtcNow().UtcDateTime.AddHours(-settings.CurrentValue.PaidReconcileHours);
                    var batch = await repository.GetProviderBatchAsync(offset, settings.CurrentValue.ReconcileBatchSize, paidSince, stoppingToken);
                    foreach (var id in batch.Ids)
                    {
                        try
                        {
                            using var paymentScope = scopes.CreateScope();
                            paymentScope.ServiceProvider.GetRequiredService<RestaurantDataScope>().Select(restaurantId);
                            await paymentScope.ServiceProvider.GetRequiredService<IPayOsPaymentService>().Synchronize(id, stoppingToken);
                        }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception error)
                        {
                            logger.LogWarning("Payment {PaymentId} reconciliation deferred: {ErrorType}.", id, error.GetType().Name);
                        }
                    }

                    offsets[restaurantId] = batch.Total == 0 || offset + batch.Ids.Count >= batch.Total ? 0 : offset + batch.Ids.Count;
                    var collectionDb = scope.ServiceProvider.GetRequiredService<BillingDbContext>();
                    var pending = collectionDb.Set<PaymentCollection>().AsNoTracking()
                        .Where(value => value.Attempts.Any(attempt => attempt.ProviderOrderCode != null
                            && (attempt.Status == "Creating" || attempt.Status == "Pending" || attempt.Status == "Unknown")));
                    var collectionOffset = collectionOffsets.GetValueOrDefault(restaurantId);
                    var total = await pending.CountAsync(stoppingToken);
                    var collectionIds = await pending.OrderBy(value => value.CreatedAt).ThenBy(value => value.PaymentCollectionId)
                        .Skip(collectionOffset).Take(settings.CurrentValue.ReconcileBatchSize)
                        .Select(value => value.PaymentCollectionId).ToArrayAsync(stoppingToken);
                    foreach (var id in collectionIds)
                    {
                        try
                        {
                            using var collectionScope = scopes.CreateScope();
                            collectionScope.ServiceProvider.GetRequiredService<RestaurantDataScope>().Select(restaurantId);
                            await collectionScope.ServiceProvider.GetRequiredService<IPaymentCollectionPaymentService>()
                                .SynchronizePending(id, stoppingToken);
                        }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception error)
                        {
                            logger.LogWarning("Collection {CollectionId} reconciliation deferred: {ErrorType}.", id, error.GetType().Name);
                        }
                    }

                    collectionOffsets[restaurantId] = total == 0 || collectionOffset + collectionIds.Length >= total
                        ? 0 : collectionOffset + collectionIds.Length;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning("Đã hoãn chu kỳ đối soát PayOS; loại lỗi {ErrorType}.", error.GetType().Name);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(settings.CurrentValue.ReconcileIntervalSeconds, 1, 3600)), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}

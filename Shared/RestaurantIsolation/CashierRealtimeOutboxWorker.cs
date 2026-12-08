using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shared.Common.Realtime;
using Shared.Persistence.Notifications;

namespace RestaurantIsolation;

public sealed class CashierRealtimeOutboxWorker<TContext>(IServiceScopeFactory scopes, IConfiguration configuration,
    ILogger<CashierRealtimeOutboxWorker<TContext>> logger) : BackgroundService where TContext : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await DispatchPending(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Tạm hoãn realtime Thu ngân: {ErrorType}.", exception.GetType().Name);
            }
        }
    }

    private async Task DispatchPending(CancellationToken ct)
    {
        var key = configuration["Notifications:ServiceKey"];
        var gateway = configuration["Notifications:GatewayUrl"]?.TrimEnd('/');
        if (string.IsNullOrEmpty(key) || key.Length < 32
            || !Uri.TryCreate(gateway, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return;
        }

        using var scope = scopes.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<NotificationOutboxRepository<TContext>>();
        var rows = await repository.GetRealtimePendingAsync(ct);
        var batch = new List<(NotificationOutbox Row, CashierStateEvent Payload)>();
        foreach (var row in rows)
        {
            try
            {
                var payload = JsonSerializer.Deserialize<CashierStateEvent>(row.Payload)
                    ?? throw new JsonException();
                if (payload.RestaurantId != row.RestaurantId || payload.EventId != row.NotificationOutboxId)
                {
                    throw new JsonException();
                }

                batch.Add((row, payload));
            }
            catch (JsonException)
            {
                await repository.RetryAsync(row.NotificationOutboxId, row.Attempts, "InvalidCashierPayload", ct);
            }
        }

        if (batch.Count == 0)
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, gateway + "/api/internal/cashier/realtime");
            request.Headers.Add("x-notification-key", key);
            request.Content = JsonContent.Create(batch.Select(value => value.Payload));
            using var client = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("CashierRealtime");
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            foreach (var value in batch)
            {
                await repository.CompleteAsync(value.Row.NotificationOutboxId, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            foreach (var value in batch)
            {
                await repository.RetryAsync(value.Row.NotificationOutboxId, value.Row.Attempts, exception.GetType().Name, ct);
            }

            logger.LogWarning("Chưa phát được realtime Thu ngân, giữ lại để thử lại: {ErrorType}.", exception.GetType().Name);
        }
    }
}

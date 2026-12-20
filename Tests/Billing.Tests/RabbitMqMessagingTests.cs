using System.Text;
using System.Text.Json;
using Billing.API.Clients;
using Billing.DAL.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using RestaurantIsolation;
using Shared.Common.Messaging;
using Shared.Common.Realtime;
using Shared.Persistence.Notifications;

namespace Billing.Tests;

public sealed class RabbitMqMessagingTests
{
    [Fact]
    public void OptionsRequireEnabledHostAndValidPort()
    {
        var disabled = new RabbitMqOptions
        {
            Enabled = false,
            Host = "rabbitmq",
            Port = 5672
        };
        Assert.False(disabled.IsConfigured());

        var invalidPort = new RabbitMqOptions
        {
            Enabled = true,
            Host = "rabbitmq",
            Port = 0
        };
        Assert.False(invalidPort.IsConfigured());

        var valid = new RabbitMqOptions
        {
            Enabled = true,
            Host = "rabbitmq",
            Port = 5672
        };
        Assert.True(valid.IsConfigured());
    }

    [Fact]
    public void GetRetryCountParsesSupportedHeaderTypes()
    {
        Assert.Equal(0, RabbitMqTopology.GetRetryCount(null));
        Assert.Equal(0, RabbitMqTopology.GetRetryCount(new BasicProperties()));

        var intProps = new BasicProperties
        {
            Headers = new Dictionary<string, object?> { [RabbitMqRoutingKeys.RetryHeader] = 2 }
        };
        Assert.Equal(2, RabbitMqTopology.GetRetryCount(intProps));

        var byteArrayProps = new BasicProperties
        {
            Headers = new Dictionary<string, object?>
            {
                [RabbitMqRoutingKeys.RetryHeader] = Encoding.UTF8.GetBytes("3")
            }
        };
        Assert.Equal(3, RabbitMqTopology.GetRetryCount(byteArrayProps));
    }

    [Fact]
    public async Task CashierRealtimeOutboxWorkerPublishesToBrokerAndRetriesOnFailure()
    {
        await using var anchor = new SqliteConnection($"Data Source=rmq-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await anchor.OpenAsync();
        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(anchor.ConnectionString).Options;
        var payload = new CashierStateEvent
        {
            RestaurantId = Guid.NewGuid(),
            Scope = "billing",
            Action = "bill_paid",
            BillId = Guid.NewGuid(),
            TableSessionIds = [Guid.NewGuid()],
            Status = "Paid"
        };

        await using (var db = new BillingDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            CashierRealtimeOutbox.Enqueue(db, payload);
            await db.SaveChangesAsync();
        }

        var broker = new FakeBrokerPublisher(failFirstAttempt: true);
        var services = new ServiceCollection();
        services.AddScoped(_ => new BillingDbContext(options));
        services.AddScoped<NotificationOutboxRepository<BillingDbContext>>();
        await using var provider = services.BuildServiceProvider();
        var config = new ConfigurationBuilder().Build();
        using var worker = new CashierRealtimeOutboxWorker<BillingDbContext>(
            provider.GetRequiredService<IServiceScopeFactory>(),
            config,
            NullLogger<CashierRealtimeOutboxWorker<BillingDbContext>>.Instance,
            broker);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await worker.StartAsync(timeout.Token);
        try
        {
            while (true)
            {
                await Task.Delay(200, timeout.Token);
                await using var db = new BillingDbContext(options);
                var row = await db.Set<NotificationOutbox>().AsNoTracking().SingleAsync(timeout.Token);
                if (row.ProcessedAt.HasValue)
                {
                    Assert.Equal(2, broker.Attempts);
                    Assert.Equal(RabbitMqRoutingKeys.RealtimeCashier, broker.LastRoutingKey);
                    break;
                }
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task LoyaltyDispatcherPublishesToRabbitMqWhenEnabled()
    {
        var broker = new FakeBrokerPublisher(failFirstAttempt: false);
        var dispatcher = new GatewayLoyaltyRealtimeDispatcher(
            new EmptyHttpClientFactory(),
            new ConfigurationBuilder().Build(),
            NullLogger<GatewayLoyaltyRealtimeDispatcher>.Instance,
            broker);

        var restaurantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        await dispatcher.DispatchPointsSettledAsync(restaurantId, customerId, billId, CancellationToken.None);

        Assert.Equal(1, broker.Attempts);
        Assert.Equal(RabbitMqRoutingKeys.RealtimeLoyalty, broker.LastRoutingKey);
        var message = JsonSerializer.Deserialize<LoyaltyRealtimeMessage>(broker.LastPayloadJson!);
        Assert.NotNull(message);
        Assert.Equal(restaurantId, message.RestaurantId);
        Assert.Equal(customerId, message.CustomerId);
        Assert.Equal(billId, message.BillId);
        Assert.Equal("points_settled", message.Action);
    }

    private sealed class FakeBrokerPublisher(bool failFirstAttempt) : IMessageBrokerPublisher
    {
        public bool IsEnabled => true;

        public int Attempts { get; private set; }

        public string? LastRoutingKey { get; private set; }

        public string? LastPayloadJson { get; private set; }

        public Task<bool> TryPublishAsync<T>(string routingKey, T payload, Guid? messageId = null, CancellationToken ct = default)
        {
            Attempts++;
            LastRoutingKey = routingKey;
            LastPayloadJson = JsonSerializer.Serialize(payload);
            if (failFirstAttempt && Attempts == 1)
            {
                return Task.FromResult(false);
            }

            return Task.FromResult(true);
        }
    }

    private sealed class EmptyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            throw new InvalidOperationException("HTTP fallback should not be called when RabbitMQ succeeds.");
        }
    }
}

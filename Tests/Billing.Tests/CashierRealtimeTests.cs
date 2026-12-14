using System.Net;
using System.Text.Json;
using Billing.DAL.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RestaurantIsolation;
using Shared.Common.Realtime;
using Shared.Persistence.Notifications;

namespace Billing.Tests;

public sealed class CashierRealtimeTests
{
    [Fact]
    public async Task RealtimeWorkerRetriesWithSameIdAndNeverConsumesInboxNotifications()
    {
        await using var anchor = new SqliteConnection($"Data Source=cashier-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await anchor.OpenAsync();
        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(anchor.ConnectionString).Options;
        var payload = Event();
        await using (var db = new BillingDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            CashierRealtimeOutbox.Enqueue(db, payload);
            db.Set<NotificationOutbox>().Add(new NotificationOutbox
            {
                NotificationOutboxId = Guid.NewGuid(),
                RestaurantId = payload.RestaurantId,
                EventKey = "NormalInbox",
                Payload = "{}",
                CreatedAt = DateTime.UtcNow,
                NextAttemptAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            var repository = new NotificationOutboxRepository<BillingDbContext>(db);
            Assert.Equal("NormalInbox", Assert.Single(await repository.GetPendingAsync(default)).EventKey);
        }

        var handler = new RetryHandler(payload.EventId);
        var services = new ServiceCollection();
        services.AddScoped(_ => new BillingDbContext(options));
        services.AddScoped<NotificationOutboxRepository<BillingDbContext>>();
        services.AddHttpClient("CashierRealtime").ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();
        using var worker = new CashierRealtimeOutboxWorker<BillingDbContext>(provider.GetRequiredService<IServiceScopeFactory>(),
            Configuration(), NullLogger<CashierRealtimeOutboxWorker<BillingDbContext>>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await worker.StartAsync(timeout.Token);
        try
        {
            while (true)
            {
                await Task.Delay(200, timeout.Token);
                await using var db = new BillingDbContext(options);
                var rows = await db.Set<NotificationOutbox>().AsNoTracking().ToArrayAsync(timeout.Token);
                var realtime = rows.Single(value => value.NotificationOutboxId == payload.EventId);
                Assert.Null(rows.Single(value => value.EventKey == "NormalInbox").ProcessedAt);
                if (realtime.ProcessedAt.HasValue)
                {
                    Assert.Equal(1, realtime.Attempts);
                    Assert.Equal(2, handler.Calls);
                    break;
                }
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static IConfiguration Configuration()
    {
        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:ServiceKey"] = new string('k', 40),
            ["Notifications:GatewayUrl"] = "http://gateway.test"
        }).Build();
    }

    private static CashierStateEvent Event()
    {
        return new CashierStateEvent
        {
            RestaurantId = Guid.NewGuid(),
            Scope = "joint-bills",
            Action = "joint_bill_paid",
            JointBillId = Guid.NewGuid(),
            BillId = Guid.NewGuid(),
            TableSessionIds = [Guid.NewGuid(), Guid.NewGuid()],
            Status = "Paid"
        };
    }

    private sealed class RetryHandler(Guid eventId) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/api/internal/cashier/realtime", request.RequestUri!.AbsolutePath);
            Assert.Equal(new string('k', 40), request.Headers.GetValues("x-notification-key").Single());
            var text = await request.Content!.ReadAsStringAsync(ct);
            var payload = JsonSerializer.Deserialize<List<CashierStateEvent>>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Equal(eventId, Assert.Single(payload).EventId);
            Calls++;
            return new HttpResponseMessage(Calls == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        }
    }
}

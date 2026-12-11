using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ordering.API.Clients;
using Ordering.BLL.Implements;
using Ordering.BLL.Interfaces;
using Ordering.Common.DTOs;
using Ordering.Common.Exceptions;
using Ordering.Common.Settings;
using Ordering.DAL.Implements;
using Ordering.DAL.Models;
using Shared.Persistence.RestaurantIsolation;
using Shared.Persistence.UnitOfWorks;
using Xunit;

namespace Ordering.Tests;

public sealed class LalamoveDeliveryTests
{
    [Fact]
    public async Task DeliveryTakeawayFlowQuotesDispatchesAndCompletesViaVerifiedWebhook()
    {
        using var app = new OrderingFlowTests.Fixture();
        var lalamove = new FakeLalamoveClient();
        var locations = new FakeRestaurantLocationClient(app.Restaurant);
        var orders = CreateOrderService(app, lalamove, locations);

        var quote = await orders.QuoteTakeawayDelivery(app.Restaurant, new TakeawayDeliveryQuoteRequestDTO
        {
            DeliveryAddress = "200 Kim Ma, Ba Dinh, Ha Noi",
            DeliveryLatitude = 21.031500m,
            DeliveryLongitude = 105.823500m
        }, default);

        Assert.Equal("q_test_001", quote.QuotationId);
        Assert.Equal(28000m, quote.FeeAmount);

        app.PaymentState = "Paid";
        var cart = await app.Carts.Takeaway(app.Restaurant, null, "Create", null, default);
        cart = await app.Carts.Takeaway(app.Restaurant, cart.CartId, "Update", new CartWriteDTO
        {
            Version = cart.Version,
            Items = app.Lines()
        }, default);

        var (created, isNew) = await orders.CreateTakeaway(app.Restaurant, "delivery-order-1", new SubmitTakeawayDTO
        {
            CartId = cart.CartId,
            CartVersion = cart.Version,
            PickupName = "Nguyen Van An",
            PickupPhone = "0901234567",
            FulfillmentType = "Delivery",
            DeliveryAddress = "200 Kim Ma, Ba Dinh, Ha Noi",
            DeliveryLatitude = 21.031500m,
            DeliveryLongitude = 105.823500m,
            DeliveryNote = "Goi truoc khi toi",
            DeliveryQuotationId = quote.QuotationId
        }, default);

        Assert.True(isNew);
        Assert.Equal("Delivery", created.FulfillmentType);
        Assert.Equal(28000m, created.DeliveryFee);
        Assert.Equal(148000m, created.TotalAmount);
        Assert.Equal("PendingConfirmation", created.Status);
        Assert.NotNull(created.Delivery);
        Assert.Equal("PendingDispatch", created.Delivery!.Status);

        // Customer cannot dispatch Lalamove driver
        var ex = await Assert.ThrowsAsync<OrderingException>(() =>
            orders.DispatchTakeawayDelivery(app.Restaurant, created.OrderId, created.Version, default));
        Assert.Equal(403, ex.StatusCode);

        // Cashier accepts and dispatches Lalamove driver
        app.Staff = true;
        app.StaffRole = "cashier";
        var accepted = await orders.AcceptTakeaway(app.Restaurant, created.OrderId, created.Version, default);
        var dispatched = await orders.DispatchTakeawayDelivery(app.Restaurant, accepted.OrderId, accepted.Version, default);

        Assert.Equal("lala_order_1", dispatched.Delivery?.ExternalOrderId);
        Assert.Equal("ASSIGNING_DRIVER", dispatched.Delivery?.Status);
        Assert.Equal("https://share.sandbox.lalamove.com/test", dispatched.Delivery?.ShareLink);

        // Idempotent dispatch does not create duplicate Lalamove order
        var redispatched = await orders.DispatchTakeawayDelivery(app.Restaurant, dispatched.OrderId, dispatched.Version, default);
        Assert.Equal(1, lalamove.CreateCalls);
        Assert.Equal("lala_order_1", redispatched.Delivery?.ExternalOrderId);

        // Simulate kitchen ready
        var orderEntity = await app.Db.Orders.Include(x => x.OrderItems).ThenInclude(x => x.KitchenTasks)
            .SingleAsync(x => x.OrderId == created.OrderId);
        orderEntity.Status = "ReadyForPickup";
        foreach (var item in orderEntity.OrderItems)
        {
            item.Status = "Ready";
            foreach (var task in item.KitchenTasks)
            {
                task.Status = "Ready";
            }
        }
        await app.Db.SaveChangesAsync();

        // Tampered webhook is rejected
        var badEx = await Assert.ThrowsAsync<OrderingException>(() =>
            orders.ProcessLalamoveWebhook("{\"bad\":true}", "/api/delivery/lalamove/webhook", default));
        Assert.Equal(401, badEx.StatusCode);

        // Verified Lalamove webhook moves order to Completed
        lalamove.NextWebhookEvent = new LalamoveWebhookEvent(
            "evt-completed-1",
            "ORDER_STATUS_CHANGED",
            1796750000,
            "lala_order_1",
            "COMPLETED",
            "https://share.sandbox.lalamove.com/test",
            "driver-99");
        var webhookResult = await orders.ProcessLalamoveWebhook("{\"eventId\":\"evt-completed-1\"}", "/api/delivery/lalamove/webhook", default);
        Assert.True(webhookResult.Received);
        Assert.Equal("Completed", webhookResult.OrderStatus);
        Assert.Equal("COMPLETED", webhookResult.DeliveryStatus);

        var finalOrder = await orders.GetTakeawayById(app.Restaurant, created.OrderId, default);
        Assert.Equal("Completed", finalOrder.Status);
        Assert.Equal("COMPLETED", finalOrder.Delivery?.Status);
        Assert.Equal("Tai Xe Test", finalOrder.Delivery?.DriverName);
    }

    [Fact]
    public void LalamoveClientVerifiesValidWebhookSignatureAndNormalizesVietnamPhones()
    {
        Assert.Equal("+84901234567", LalamoveClient.NormalizeVietnamPhone("0901234567"));
        Assert.Equal("+84901234567", LalamoveClient.NormalizeVietnamPhone("+84901234567"));

        var settings = new LalamoveSettings
        {
            ApiKey = "pk_test_demo",
            ApiSecret = "sk_test_secret_demo",
            WebhookPath = "/api/delivery/lalamove/webhook"
        };
        var client = new LalamoveClient(
            new HttpClient(),
            new StaticOptionsMonitor<LalamoveSettings>(settings),
            TimeProvider.System,
            NullLogger<LalamoveClient>.Instance);

        var dataJson = "{\"order\":{\"orderId\":\"123456\",\"status\":\"ON_GOING\",\"driverId\":\"drv_1\",\"shareLink\":\"https://share.sandbox.lalamove.com/1\"}}";
        var timestamp = 1796750000L;
        var path = "/api/delivery/lalamove/webhook";
        var rawToSign = $"{timestamp}\r\nPOST\r\n{path}\r\n\r\n{dataJson}";
        var sig = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(settings.ApiSecret),
            Encoding.UTF8.GetBytes(rawToSign)));

        var payload = $"{{\"apiKey\":\"{settings.ApiKey}\",\"timestamp\":{timestamp},\"signature\":\"{sig}\",\"eventId\":\"evt_1\",\"eventType\":\"ORDER_STATUS_CHANGED\",\"data\":{dataJson}}}";

        Assert.True(client.TryVerifyAndParseWebhook(payload, path, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal("123456", parsed!.ExternalOrderId);
        Assert.Equal("ON_GOING", parsed.Status);
        Assert.Equal("drv_1", parsed.DriverId);

        var tampered = payload.Replace("ON_GOING", "COMPLETED");
        Assert.False(client.TryVerifyAndParseWebhook(tampered, path, out _));

        Assert.Contains(
            "ngoài phạm vi phục vụ",
            LalamoveClient.FormatErrorMessage(
                "ERR_INVALID_FIELD",
                "Given latitude/longitude is out of service area.",
                System.Net.HttpStatusCode.UnprocessableEntity));
    }

    [Fact]
    public async Task ProcessLalamoveWebhookSelectsRestaurantScopeWhenUnscoped()
    {
        using var app = new OrderingFlowTests.Fixture(withRestaurantScope: true);
        var lalamove = new FakeLalamoveClient();
        var locations = new FakeRestaurantLocationClient(app.Restaurant);
        var orders = CreateOrderService(app, lalamove, locations);

        app.PaymentState = "Paid";
        var cart = await app.Carts.Takeaway(app.Restaurant, null, "Create", null, default);
        cart = await app.Carts.Takeaway(app.Restaurant, cart.CartId, "Update", new CartWriteDTO
        {
            Version = cart.Version,
            Items = app.Lines()
        }, default);

        var (created, _) = await orders.CreateTakeaway(app.Restaurant, "delivery-scoped-webhook", new SubmitTakeawayDTO
        {
            CartId = cart.CartId,
            CartVersion = cart.Version,
            PickupName = "Nguyen Van An",
            PickupPhone = "0901234567",
            FulfillmentType = "Delivery",
            DeliveryAddress = "200 Kim Ma, Ba Dinh, Ha Noi",
            DeliveryLatitude = 21.031500m,
            DeliveryLongitude = 105.823500m,
            DeliveryQuotationId = "q_test_001"
        }, default);

        app.Staff = true;
        app.StaffRole = "cashier";
        var accepted = await orders.AcceptTakeaway(app.Restaurant, created.OrderId, created.Version, default);
        await orders.DispatchTakeawayDelivery(app.Restaurant, accepted.OrderId, accepted.Version, default);

        var unscoped = new RestaurantDataScope();
        await using var webhookDb = new OrderingFlowTests.TestDb(
            new DbContextOptionsBuilder<OrderingDbContext>().UseSqlite(app.Connection).Options,
            unscoped);
        var webhookService = CreateOrderService(app, webhookDb, unscoped, lalamove, locations);
        lalamove.NextWebhookEvent = new LalamoveWebhookEvent(
            "evt-scoped-1",
            "ORDER_STATUS_CHANGED",
            1796750010,
            "lala_order_1",
            "PICKED_UP",
            "https://share.sandbox.lalamove.com/test",
            "driver-99");

        var result = await webhookService.ProcessLalamoveWebhook("{\"eventId\":\"evt-scoped-1\"}", "/api/delivery/lalamove/webhook", default);

        Assert.True(result.Received);
        Assert.Equal("PICKED_UP", result.DeliveryStatus);
        Assert.Equal(app.Restaurant, unscoped.RestaurantId);
    }

    [Fact]
    public async Task KitchenFinishingAfterLalamoveCompletedMovesDeliveryOrderToCompleted()
    {
        using var app = new OrderingFlowTests.Fixture();
        var lalamove = new FakeLalamoveClient();
        var locations = new FakeRestaurantLocationClient(app.Restaurant);
        var orders = CreateOrderService(app, lalamove, locations);

        app.PaymentState = "Paid";
        var cart = await app.Carts.Takeaway(app.Restaurant, null, "Create", null, default);
        cart = await app.Carts.Takeaway(app.Restaurant, cart.CartId, "Update", new CartWriteDTO
        {
            Version = cart.Version,
            Items = app.Lines()
        }, default);

        var (created, _) = await orders.CreateTakeaway(app.Restaurant, "delivery-kitchen-late", new SubmitTakeawayDTO
        {
            CartId = cart.CartId,
            CartVersion = cart.Version,
            PickupName = "Nguyen Van An",
            PickupPhone = "0901234567",
            FulfillmentType = "Delivery",
            DeliveryAddress = "200 Kim Ma, Ba Dinh, Ha Noi",
            DeliveryLatitude = 21.031500m,
            DeliveryLongitude = 105.823500m,
            DeliveryQuotationId = "q_test_001"
        }, default);

        app.Staff = true;
        app.StaffRole = "cashier";
        var accepted = await orders.AcceptTakeaway(app.Restaurant, created.OrderId, created.Version, default);
        await orders.DispatchTakeawayDelivery(app.Restaurant, accepted.OrderId, accepted.Version, default);

        lalamove.NextWebhookEvent = new LalamoveWebhookEvent(
            "evt-early-completed",
            "ORDER_STATUS_CHANGED",
            1796750020,
            "lala_order_1",
            "COMPLETED",
            "https://share.sandbox.lalamove.com/test",
            "driver-99");
        var earlyWebhook = await orders.ProcessLalamoveWebhook("{\"eventId\":\"evt-early-completed\"}", "/api/delivery/lalamove/webhook", default);
        Assert.Equal("Accepted", earlyWebhook.OrderStatus);
        Assert.Equal("COMPLETED", earlyWebhook.DeliveryStatus);

        var kitchenAccess = new FakeKitchenAccess(app.User, app.Restaurant);
        var kitchen = new KitchenTaskService(
            new KitchenTaskRepository(app.Db),
            new OrderingTransaction(new UnitOfWork<OrderingDbContext>(app.Db)),
            kitchenAccess,
            kitchenAccess,
            TimeProvider.System,
            new CheckoutLockRepository(app.Db));

        var task = await app.Db.KitchenTasks.SingleAsync();
        await kitchen.SetStatus(task.KitchenTaskId, "Cooking", null, default);
        var readyResult = await kitchen.SetStatus(task.KitchenTaskId, "Ready", null, default);

        Assert.Equal("Served", readyResult.Status);
        Assert.Equal("Completed", readyResult.OrderStatus);

        var finalOrder = await orders.GetTakeawayById(app.Restaurant, created.OrderId, default);
        Assert.Equal("Completed", finalOrder.Status);
        Assert.Equal("COMPLETED", finalOrder.Delivery?.Status);
    }

    [Fact]
    public async Task ReconcileTakeawayDeliveriesPublishesOnlyWhenDeliveryStateChanges()
    {
        using var app = new OrderingFlowTests.Fixture(withRestaurantScope: true);
        var lalamove = new FakeLalamoveClient();
        var locations = new FakeRestaurantLocationClient(app.Restaurant);
        var orders = CreateOrderService(app, app.Db, null, lalamove, locations);

        app.PaymentState = "Paid";
        var cart = await app.Carts.Takeaway(app.Restaurant, null, "Create", null, default);
        cart = await app.Carts.Takeaway(app.Restaurant, cart.CartId, "Update", new CartWriteDTO
        {
            Version = cart.Version,
            Items = app.Lines()
        }, default);

        var (created, _) = await orders.CreateTakeaway(app.Restaurant, "delivery-reconcile-1", new SubmitTakeawayDTO
        {
            CartId = cart.CartId,
            CartVersion = cart.Version,
            PickupName = "Nguyen Van An",
            PickupPhone = "0901234567",
            FulfillmentType = "Delivery",
            DeliveryAddress = "200 Kim Ma, Ba Dinh, Ha Noi",
            DeliveryLatitude = 21.031500m,
            DeliveryLongitude = 105.823500m,
            DeliveryQuotationId = "q_test_001"
        }, default);

        app.Staff = true;
        app.StaffRole = "cashier";
        var accepted = await orders.AcceptTakeaway(app.Restaurant, created.OrderId, created.Version, default);
        await orders.DispatchTakeawayDelivery(app.Restaurant, accepted.OrderId, accepted.Version, default);

        var firstUpdates = await orders.ReconcileTakeawayDeliveries(default);
        Assert.Single(firstUpdates);
        Assert.Equal("ON_GOING", firstUpdates[0].DeliveryStatus);
        Assert.Equal("delivery_updated", firstUpdates[0].Action);

        // No change on second tick -> no duplicate realtime notifications
        var secondUpdates = await orders.ReconcileTakeawayDeliveries(default);
        Assert.Empty(secondUpdates);

        // Kitchen marks Ready, then Lalamove completes without webhook -> auto completes
        var orderEntity = await app.Db.Orders.Include(x => x.OrderItems).ThenInclude(x => x.KitchenTasks)
            .SingleAsync(x => x.OrderId == created.OrderId);
        orderEntity.Status = "ReadyForPickup";
        foreach (var item in orderEntity.OrderItems)
        {
            item.Status = "Ready";
            foreach (var task in item.KitchenTasks)
            {
                task.Status = "Ready";
            }
        }
        await app.Db.SaveChangesAsync();

        lalamove.NextOrderStatus = "COMPLETED";
        var thirdUpdates = await orders.ReconcileTakeawayDeliveries(default);
        Assert.Single(thirdUpdates);
        Assert.Equal("Completed", thirdUpdates[0].OrderStatus);
        Assert.Equal("COMPLETED", thirdUpdates[0].DeliveryStatus);
    }

    private static OrderService CreateOrderService(
        OrderingFlowTests.Fixture app,
        ILalamoveClient lalamove,
        IRestaurantLocationClient locations)
    {
        return CreateOrderService(app, app.Db, null, lalamove, locations);
    }

    private static OrderService CreateOrderService(
        OrderingFlowTests.Fixture app,
        OrderingDbContext db,
        RestaurantDataScope? scope,
        ILalamoveClient lalamove,
        IRestaurantLocationClient locations)
    {
        var carts = new CartRepository(db);
        var transaction = new OrderingTransaction(new UnitOfWork<OrderingDbContext>(db));
        return new OrderService(
            new OrderRepository(db, scope),
            carts,
            new KitchenTaskRepository(db),
            transaction,
            app,
            app,
            Options.Create(new OrderingSettings()),
            TimeProvider.System,
            new CheckoutLockRepository(db),
            app,
            app,
            app,
            lalamove,
            locations);
    }

    private sealed class FakeKitchenAccess(Guid user, Guid restaurant) : IKitchenStationAccess, ICookingInventoryClient
    {
        public Task<IReadOnlyList<Guid>> GetOnlineRestaurantIdsAsync(CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyList<Guid>>([restaurant]);
        }

        public Task RequireAsync(bool write, CancellationToken ct) => Task.CompletedTask;

        public Task<Guid> RequireKitchenTaskAccessAsync(CancellationToken ct) => Task.FromResult(user);

        public Task<IReadOnlyDictionary<Guid, decimal>> DeductCookingIngredientsAsync(
            Guid id, IReadOnlyList<KitchenTask> tasks, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        }
    }

    private sealed class FakeRestaurantLocationClient(Guid restaurantId) : IRestaurantLocationClient
    {
        public Task<RestaurantLocationInfo> GetLocationAsync(Guid id, CancellationToken ct)
        {
            return Task.FromResult(new RestaurantLocationInfo(
                restaurantId,
                "Sen Viet",
                "18 Trang Tien, Hoan Kiem, Ha Noi",
                "02439876543",
                21.024500m,
                105.854200m));
        }
    }

    private sealed class FakeLalamoveClient : ILalamoveClient
    {
        public bool IsConfigured => true;
        public int CreateCalls { get; private set; }
        public string NextOrderStatus { get; set; } = "ON_GOING";
        public LalamoveWebhookEvent? NextWebhookEvent { get; set; }

        public Task<LalamoveQuotationResult> GetQuotationAsync(
            LalamoveStop pickup, LalamoveStop dropoff, string? serviceType, CancellationToken ct)
        {
            return Task.FromResult(new LalamoveQuotationResult(
                "q_test_001",
                "MOTORCYCLE",
                28000m,
                "VND",
                DateTimeOffset.UtcNow.AddMinutes(5),
                "stop_pickup_1",
                "stop_dropoff_1",
                4200));
        }

        public Task<LalamoveOrderSnapshot> CreateOrderAsync(LalamoveOrderDispatchCommand command, CancellationToken ct)
        {
            CreateCalls++;
            return Task.FromResult(new LalamoveOrderSnapshot(
                $"lala_order_{CreateCalls}",
                "ASSIGNING_DRIVER",
                28000m,
                "VND",
                "https://share.sandbox.lalamove.com/test",
                null,
                null,
                null,
                null));
        }

        public Task<LalamoveOrderSnapshot> GetOrderAsync(string externalOrderId, CancellationToken ct)
        {
            return Task.FromResult(new LalamoveOrderSnapshot(
                externalOrderId,
                NextOrderStatus,
                28000m,
                "VND",
                "https://share.sandbox.lalamove.com/test",
                "driver-99",
                null,
                null,
                null));
        }

        public Task<LalamoveDriverSnapshot?> GetDriverAsync(string externalOrderId, string driverId, CancellationToken ct)
        {
            return Task.FromResult<LalamoveDriverSnapshot?>(new LalamoveDriverSnapshot(
                driverId,
                "Tai Xe Test",
                "+84988888888",
                "29A1-99999"));
        }

        public Task CancelOrderAsync(string externalOrderId, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public bool TryVerifyAndParseWebhook(string rawBody, string requestPath, out LalamoveWebhookEvent? webhookEvent)
        {
            if (NextWebhookEvent is not null && rawBody.Contains(NextWebhookEvent.EventId, StringComparison.Ordinal))
            {
                webhookEvent = NextWebhookEvent;
                return true;
            }

            webhookEvent = null;
            return false;
        }
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

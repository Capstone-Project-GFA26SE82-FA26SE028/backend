using System.Text.Json;
using ApiGateway.Controllers.Billing;
using ApiGateway.Controllers.Ordering;
using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Billing;
using Backend.Contracts.Ordering;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Restaurant.Tests;

public sealed class TakeawayRealtimeTests
{
    [Fact]
    public async Task TakeawayRealtimePublisherSendsToCustomerUserGroup()
    {
        var customerId = Guid.NewGuid();
        var restaurantId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var hubContext = new RecordingHubContext();
        var publisher = new TakeawayRealtimePublisher(hubContext, NullLogger<TakeawayRealtimePublisher>.Instance);

        await publisher.PublishOrderUpdatedAsync(new TakeawayOrderRealtimeEvent
        {
            CustomerUserId = customerId,
            RestaurantId = restaurantId,
            OrderId = orderId,
            Action = "accepted",
            Status = "Accepted",
            PaymentStatus = "Paid"
        }, CancellationToken.None);

        Assert.Single(hubContext.Sent);
        var (groupName, method, arg) = hubContext.Sent[0];
        Assert.Equal(NotificationHub.UserGroup(customerId), groupName);
        Assert.Equal("TakeawayOrderUpdated", method);
        var payload = Assert.IsType<TakeawayOrderRealtimeEvent>(arg);
        Assert.Equal(orderId, payload.OrderId);
        Assert.Equal("accepted", payload.Action);
        Assert.Equal("Accepted", payload.Status);
    }

    [Fact]
    public async Task TakeawayOrderControllerPublishesEventsForLifecycleMutations()
    {
        var customerId = Guid.NewGuid();
        var restaurantId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var publisher = new RecordingTakeawayPublisher();

        var controller = new TakeawayOrderController(
            new FakeOrderGrpcClient(customerId, restaurantId, orderId),
            publisher,
            Options.Create(new OrderingClientSettings { TimeoutSeconds = 10 }))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        await controller.Create(restaurantId, new CreateTakeawayDTO
        {
            CartId = Guid.NewGuid(),
            CartVersion = "v1",
            PickupName = "Khach",
            PickupPhone = "0900000000"
        }, "idem-1", CancellationToken.None);
        await controller.Accept(restaurantId, orderId, new TakeawayActionDTO { Version = "v1" }, CancellationToken.None);
        await controller.Collect(restaurantId, orderId, new TakeawayActionDTO { Version = "v2", PickupCode = "1234", HandoverConfirmed = true }, CancellationToken.None);
        await controller.Cancel(restaurantId, orderId, new TakeawayActionDTO { Version = "v1" }, CancellationToken.None);
        await controller.Reject(restaurantId, orderId, new TakeawayActionDTO { Version = "v1", Reason = "Het mon" }, CancellationToken.None);

        Assert.Equal(["created", "accepted", "completed", "cancelled", "rejected"], publisher.Events.Select(e => e.Action).ToArray());
        Assert.All(publisher.Events, e =>
        {
            Assert.Equal(customerId, e.CustomerUserId);
            Assert.Equal(restaurantId, e.RestaurantId);
            Assert.Equal(orderId, e.OrderId);
        });
    }

    [Fact]
    public async Task KitchenAndWebhookControllersPublishTakeawayOrderUpdatedEvents()
    {
        var customerId = Guid.NewGuid();
        var restaurantId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var publisher = new RecordingTakeawayPublisher();

        var kitchenController = new KitchenTaskController(
            new FakeTakeawayKitchenGrpcClient(restaurantId, orderId, taskId, customerId),
            new FakeTableGrpcClient(),
            new NoopSessionPublisher(),
            new NoopKitchenPublisher(),
            new StaticScopeResolver(restaurantId),
            Options.Create(new OrderingClientSettings { TimeoutSeconds = 10 }),
            publisher)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        await kitchenController.SetStatus(taskId, new KitchenTaskStatusDTO { Status = "Cooking", Version = "v1" }, CancellationToken.None);
        await kitchenController.StartBatch(new KitchenBatchActionDTO { TaskIds = [taskId] }, CancellationToken.None);
        await kitchenController.CompleteBatch(new KitchenBatchActionDTO { TaskIds = [taskId] }, CancellationToken.None);

        var webhookController = new PaymentWebhookController(
            new FakePaymentWebhookGrpcClient(orderId, restaurantId, customerId),
            Options.Create(new PayOsGatewaySettings { TimeoutSeconds = 10 }),
            publisher)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        using var doc = JsonDocument.Parse("{\"data\":{\"orderCode\":123}}");
        await webhookController.Process(doc.RootElement, CancellationToken.None, restaurantId);

        Assert.Equal(["task_status", "batch_started", "batch_completed", "payment_updated"], publisher.Events.Select(e => e.Action).ToArray());
        Assert.Equal("Cooking", publisher.Events[0].Status);
        Assert.Equal("ReadyForPickup", publisher.Events[2].Status);
        Assert.All(publisher.Events, e =>
        {
            Assert.Equal(customerId, e.CustomerUserId);
            Assert.Equal(restaurantId, e.RestaurantId);
            Assert.Equal(orderId, e.OrderId);
        });
    }

    private sealed class RecordingTakeawayPublisher : ITakeawayRealtimePublisher
    {
        public List<TakeawayOrderRealtimeEvent> Events { get; } = [];

        public Task PublishOrderUpdatedAsync(TakeawayOrderRealtimeEvent payload, CancellationToken ct)
        {
            Events.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class NoopSessionPublisher : ITableSessionRealtimePublisher
    {
        public Task PublishOrdersUpdatedAsync(TableSessionOrdersRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
        public Task PublishStaffCallUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
        public Task PublishPaymentRequestUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
        public Task PublishBillingUpdatedAsync(TableSessionBillingRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NoopKitchenPublisher : IKitchenRealtimePublisher
    {
        public Task PublishKitchenUpdatedAsync(KitchenRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class StaticScopeResolver(Guid restaurantId) : IRestaurantStaffScopeResolver
    {
        public Task<Guid?> ResolveRestaurantIdAsync(HttpContext? httpContext, CancellationToken ct)
            => Task.FromResult<Guid?>(restaurantId);
    }

    private sealed class FakeTableGrpcClient : TableGrpc.TableGrpcClient
    {
        public override AsyncUnaryCall<TableCodeListReply> GetDisplayCodesAsync(
            TableCodeListRequest request,
            CallOptions options)
            => Unary(new TableCodeListReply());
    }

    private sealed class FakeOrderGrpcClient(Guid customerId, Guid restaurantId, Guid orderId) : OrderGrpc.OrderGrpcClient
    {
        public override AsyncUnaryCall<CreateOrderReply> CreateTakeawayAsync(TakeawayCreateRequest request, CallOptions options)
            => Unary(new CreateOrderReply { Created = true, Result = Order("PendingPayment", "Pending") });

        public override AsyncUnaryCall<OrderInfo> AcceptTakeawayAsync(TakeawayIdRequest request, CallOptions options)
            => Unary(Order("Accepted", "Paid"));

        public override AsyncUnaryCall<OrderInfo> CollectTakeawayAsync(TakeawayIdRequest request, CallOptions options)
            => Unary(Order("Completed", "Paid"));

        public override AsyncUnaryCall<OrderInfo> CancelTakeawayAsync(TakeawayIdRequest request, CallOptions options)
            => Unary(Order("Cancelled", "RefundPending"));

        public override AsyncUnaryCall<OrderInfo> RejectTakeawayAsync(TakeawayIdRequest request, CallOptions options)
            => Unary(Order("Rejected", "RefundPending"));

        private OrderInfo Order(string status, string paymentStatus) => new()
        {
            OrderId = orderId.ToString(),
            OrderNumber = "TA-0001",
            RestaurantId = restaurantId.ToString(),
            CustomerUserId = customerId.ToString(),
            Channel = "Takeaway",
            Source = "Customer",
            Status = status,
            PaymentStatus = paymentStatus,
            Version = "v1",
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            TotalAmount = "50000"
        };
    }

    private sealed class FakeTakeawayKitchenGrpcClient(Guid restaurantId, Guid orderId, Guid taskId, Guid customerId)
        : KitchenTaskGrpc.KitchenTaskGrpcClient
    {
        public override AsyncUnaryCall<KitchenTaskInfo> SetStatusAsync(KitchenTaskStatusRequest request, CallOptions options)
        {
            return Unary(new KitchenTaskInfo
            {
                KitchenTaskId = taskId.ToString(),
                KitchenStationId = Guid.NewGuid().ToString(),
                KitchenStationCode = "HOT",
                KitchenStationName = "Hot",
                OrderItemId = Guid.NewGuid().ToString(),
                OrderId = orderId.ToString(),
                OrderNumber = "TA-0001",
                ItemId = Guid.NewGuid().ToString(),
                NameSnapshot = "Pho",
                Quantity = 1,
                Status = request.Status,
                Priority = 50,
                QueuedAt = DateTimeOffset.UtcNow.ToString("O"),
                Version = "v2",
                Channel = "Takeaway",
                CustomerUserId = customerId.ToString(),
                OrderStatus = "Cooking"
            });
        }

        public override AsyncUnaryCall<KitchenBatchActionReply> StartBatchAsync(KitchenBatchActionRequest request, CallOptions options)
        {
            var reply = new KitchenBatchActionReply { AffectedCount = 1, Status = "Cooking" };
            reply.TakeawayOrders.Add(new TakeawayOrderTargetInfo
            {
                OrderId = orderId.ToString(),
                RestaurantId = restaurantId.ToString(),
                CustomerUserId = customerId.ToString(),
                Status = "Cooking"
            });
            return Unary(reply);
        }

        public override AsyncUnaryCall<KitchenBatchActionReply> CompleteBatchAsync(KitchenBatchActionRequest request, CallOptions options)
        {
            var reply = new KitchenBatchActionReply { AffectedCount = 1, Status = "Ready" };
            reply.TakeawayOrders.Add(new TakeawayOrderTargetInfo
            {
                OrderId = orderId.ToString(),
                RestaurantId = restaurantId.ToString(),
                CustomerUserId = customerId.ToString(),
                Status = "ReadyForPickup"
            });
            return Unary(reply);
        }
    }

    private sealed class FakePaymentWebhookGrpcClient(Guid orderId, Guid restaurantId, Guid customerId)
        : PaymentWebhookGrpc.PaymentWebhookGrpcClient
    {
        public override AsyncUnaryCall<PaymentWebhookReply> ProcessAsync(PaymentWebhookRequest request, CallOptions options)
        {
            return Unary(new PaymentWebhookReply
            {
                Received = true,
                TakeawayOrderId = orderId.ToString(),
                TakeawayRestaurantId = restaurantId.ToString(),
                TakeawayCustomerId = customerId.ToString()
            });
        }
    }

    private sealed class RecordingHubContext : IHubContext<NotificationHub>
    {
        private readonly RecordingClients clients = new();
        public List<(string GroupName, string Method, object? Arg)> Sent => clients.Sent;
        public IHubClients Clients => clients;
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class RecordingClients : IHubClients
    {
        public List<(string GroupName, string Method, object? Arg)> Sent { get; } = [];
        public IClientProxy All => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Client(string connectionId) => throw new NotSupportedException();
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        public IClientProxy Group(string groupName) => new RecordingProxy(Sent, groupName);
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy User(string userId) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }

    private sealed class RecordingProxy(List<(string GroupName, string Method, object? Arg)> sent, string groupName) : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            sent.Add((groupName, method, args.FirstOrDefault()));
            return Task.CompletedTask;
        }
    }

    private static AsyncUnaryCall<T> Unary<T>(T value) where T : class
    {
        return new AsyncUnaryCall<T>(
            Task.FromResult(value),
            Task.FromResult(new Metadata()),
            () => Status.DefaultSuccess,
            () => new Metadata(),
            () => { });
    }
}

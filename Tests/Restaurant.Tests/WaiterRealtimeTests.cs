using ApiGateway.Controllers.Billing;
using ApiGateway.Controllers.RestaurantManagement;
using ApiGateway.DTOs.Billing;
using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Billing;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Restaurant.Tests;

public sealed class WaiterRealtimeTests
{
    [Fact]
    public async Task TableSessionAndReservationControllersPublishWaiterUpdatedEvents()
    {
        var restaurantId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var tableId = Guid.NewGuid();
        var reservationId = Guid.NewGuid();

        var staffPublisher = new RecordingStaffPublisher();
        var scopeResolver = new StaticScopeResolver(restaurantId);

        var sessionController = new TableSessionController(
            new FakeTableSessionGrpcClient(restaurantId, sessionId, tableId),
            staffPublisher,
            scopeResolver)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        await sessionController.OpenForWaiter(tableId, CancellationToken.None);
        await sessionController.Scan(new ScanTableSessionDto { Token = "qr-token" }, CancellationToken.None);
        await sessionController.CancelForSession(sessionId, CancellationToken.None);

        Assert.Equal(3, staffPublisher.Events.Count);
        Assert.Equal("tables", staffPublisher.Events[0].Scope);
        Assert.Equal("session_opened", staffPublisher.Events[0].Action);
        Assert.Equal("session_opened", staffPublisher.Events[1].Action);
        Assert.Equal("session_cancelled", staffPublisher.Events[2].Action);

        var customerPublisher = new RecordingCustomerReservationPublisher();
        var customerId = Guid.NewGuid();
        var reservationController = new ReservationController(
            new FakeReservationGrpcClient(restaurantId, reservationId, sessionId, customerId),
            staffPublisher,
            customerPublisher)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        await reservationController.Create(new CreateReservationDto
        {
            RestaurantId = restaurantId,
            ContactName = "A",
            Phone = "0900000000",
            PartySize = 4,
            StartAt = DateTimeOffset.UtcNow.AddHours(2).ToString("O")
        }, CancellationToken.None);
        await reservationController.CheckIn(reservationId, CancellationToken.None);

        Assert.Equal(5, staffPublisher.Events.Count);
        Assert.Equal("reservations", staffPublisher.Events[3].Scope);
        Assert.Equal("created", staffPublisher.Events[3].Action);
        Assert.Equal("checked_in", staffPublisher.Events[4].Action);

        Assert.Equal(2, customerPublisher.Events.Count);
        Assert.Equal(customerId, customerPublisher.Events[0].CustomerUserId);
        Assert.Equal("created", customerPublisher.Events[0].Action);
        Assert.Equal("checked_in", customerPublisher.Events[1].Action);

        await reservationController.Confirm(reservationId, new ConfirmReservationDto
        {
            TableIds = [tableId]
        }, CancellationToken.None);
        Assert.Equal(3, customerPublisher.Events.Count);
        Assert.Equal("confirmed", customerPublisher.Events[2].Action);
        Assert.Equal("Confirmed", customerPublisher.Events[2].Status);
        Assert.Equal("VIP", customerPublisher.Events[2].AssignedAreaName);
        Assert.Equal(["VIP-01"], customerPublisher.Events[2].AssignedTableCodes);
    }

    [Fact]
    public async Task CustomerReservationRealtimePublisherSendsToCustomerUserGroup()
    {
        var customerId = Guid.NewGuid();
        var restaurantId = Guid.NewGuid();
        var reservationId = Guid.NewGuid();
        var notificationHub = new RecordingNotificationHubContext();
        var publisher = new CustomerReservationRealtimePublisher(
            notificationHub,
            NullLogger<CustomerReservationRealtimePublisher>.Instance);

        await publisher.PublishReservationUpdatedAsync(new CustomerReservationRealtimeEvent
        {
            CustomerUserId = customerId,
            RestaurantId = restaurantId,
            ReservationId = reservationId,
            RestaurantName = "Sen Viet",
            Action = "confirmed",
            Status = "Confirmed",
            AssignedAreaName = "VIP",
            AssignedTableCodes = ["VIP-01"]
        }, CancellationToken.None);

        Assert.Single(notificationHub.Sent);
        Assert.Equal(NotificationHub.UserGroup(customerId), notificationHub.Sent[0].GroupName);
        Assert.Equal("ReservationUpdated", notificationHub.Sent[0].Method);
        var payload = Assert.IsType<CustomerReservationRealtimeEvent>(notificationHub.Sent[0].Args[0]);
        Assert.Equal(reservationId, payload.ReservationId);
        Assert.Equal("confirmed", payload.Action);
    }

    [Fact]
    public async Task InternalReservationRealtimeEndpointRequiresServiceKeyAndBroadcastsToStaffAndCustomer()
    {
        const string validKey = "50d87dc2f5083002ee45abdc1167c83eaec09252f103b327b8ac2d1fbf29478b";
        var staffPublisher = new RecordingStaffPublisher();
        var customerPublisher = new RecordingCustomerReservationPublisher();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Notifications:ServiceKey"] = validKey
            })
            .Build();
        var controller = new InternalReservationRealtimeController(staffPublisher, customerPublisher, config)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        var payload = new[]
        {
            new InternalReservationRealtimeRequest
            {
                ReservationId = Guid.NewGuid(),
                RestaurantId = Guid.NewGuid(),
                RestaurantName = "Sen Viet",
                CustomerUserRef = Guid.NewGuid(),
                Action = "expired",
                Status = "Expired"
            },
            new InternalReservationRealtimeRequest
            {
                ReservationId = Guid.NewGuid(),
                RestaurantId = Guid.NewGuid(),
                RestaurantName = "Sen Viet",
                CustomerUserRef = Guid.NewGuid(),
                Action = "no_show",
                Status = "NoShow"
            }
        };

        var forbidden = await controller.Publish(payload, CancellationToken.None);
        Assert.Equal(403, Assert.IsType<ObjectResult>(forbidden).StatusCode);
        Assert.Empty(staffPublisher.Events);
        Assert.Empty(customerPublisher.Events);

        controller.HttpContext.Request.Headers["x-notification-key"] = validKey;
        var ok = await controller.Publish(payload, CancellationToken.None);
        Assert.IsType<OkObjectResult>(ok);
        Assert.Equal(["expired", "no_show"], staffPublisher.Events.Select(e => e.Action).ToArray());
        Assert.Equal(["expired", "no_show"], customerPublisher.Events.Select(e => e.Action).ToArray());
    }

    [Fact]
    public async Task CashHandoverControllerPublishesWaiterCashCollectionEvents()
    {
        var restaurantId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var checkoutId = Guid.NewGuid();
        var staffPublisher = new RecordingStaffPublisher();

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Authorization = "Bearer waiter-token";

        var controller = new CashHandoverController(
            new FakeCashHandoverGrpcClient(restaurantId, paymentId, billId),
            staffPublisher,
            Options.Create(new BillingClientSettings { TimeoutSeconds = 10 }))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            }
        };

        await controller.Create(
            billId,
            "idem-1",
            new CreateCashHandoverDTO { CheckoutId = checkoutId, CashReceived = 100000 },
            CancellationToken.None);
        await controller.Confirm(
            paymentId,
            new ConfirmCashHandoverDTO { ConfirmedAmount = 100000 },
            CancellationToken.None);

        Assert.Equal(2, staffPublisher.Events.Count);
        Assert.Equal("cash-collection", staffPublisher.Events[0].Scope);
        Assert.Equal("cash_handover_created", staffPublisher.Events[0].Action);
        Assert.Equal("cash_handover_confirmed", staffPublisher.Events[1].Action);
    }

    [Fact]
    public async Task RestaurantStaffRealtimePublisherSendsToRestaurantGroup()
    {
        var restaurantId = Guid.NewGuid();
        var hubContext = new RecordingHubContext();
        var publisher = new RestaurantStaffRealtimePublisher(
            hubContext,
            NullLogger<RestaurantStaffRealtimePublisher>.Instance);

        await publisher.PublishWaiterUpdatedAsync(new RestaurantStaffRealtimeEvent
        {
            RestaurantId = restaurantId,
            Scope = "orders",
            Action = "order_created"
        }, CancellationToken.None);

        Assert.Single(hubContext.Sent);
        Assert.Equal(RestaurantStaffHub.RestaurantGroup(restaurantId), hubContext.Sent[0].GroupName);
        Assert.Equal("WaiterUpdated", hubContext.Sent[0].Method);
    }

    private sealed class RecordingStaffPublisher : IRestaurantStaffRealtimePublisher
    {
        public List<RestaurantStaffRealtimeEvent> Events { get; } = [];

        public Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            Events.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticScopeResolver(Guid restaurantId) : IRestaurantStaffScopeResolver
    {
        public Task<Guid?> ResolveRestaurantIdAsync(HttpContext? httpContext, CancellationToken ct)
        {
            return Task.FromResult<Guid?>(restaurantId);
        }
    }

    private sealed class FakeTableSessionGrpcClient(Guid restaurantId, Guid sessionId, Guid tableId)
        : TableSessionGrpc.TableSessionGrpcClient
    {
        public override AsyncUnaryCall<TableSessionScanReply> OpenForWaiterAsync(IdRequest request, CallOptions options)
        {
            return Wrap(BuildScan(true));
        }

        public override AsyncUnaryCall<TableSessionScanReply> ScanAsync(QrTokenRequest request, CallOptions options)
        {
            return Wrap(BuildScan(true));
        }

        public override AsyncUnaryCall<Google.Protobuf.WellKnownTypes.Empty> CloseEmptySessionAsync(IdRequest request, CallOptions options)
        {
            return Wrap(new Google.Protobuf.WellKnownTypes.Empty());
        }

        private TableSessionScanReply BuildScan(bool isNew)
        {
            return new TableSessionScanReply
            {
                TableSessionId = sessionId.ToString(),
                TableId = tableId.ToString(),
                TableCode = "T01",
                AreaId = Guid.NewGuid().ToString(),
                RestaurantId = restaurantId.ToString(),
                RestaurantName = "Demo",
                AreaName = "Main",
                Status = "Open",
                OpenedAt = DateTimeOffset.UtcNow.ToString("O"),
                IsNewSession = isNew
            };
        }

        private static AsyncUnaryCall<T> Wrap<T>(T value)
        {
            return new AsyncUnaryCall<T>(
                Task.FromResult(value),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeReservationGrpcClient(Guid restaurantId, Guid reservationId, Guid sessionId, Guid? customerId = null)
        : ReservationGrpc.ReservationGrpcClient
    {
        public override AsyncUnaryCall<ReservationInfo> CreateAsync(CreateReservationRequest request, CallOptions options)
        {
            return Wrap(Build("Pending"));
        }

        public override AsyncUnaryCall<ReservationInfo> ConfirmAsync(ConfirmReservationRequest request, CallOptions options)
        {
            var info = Build("Confirmed");
            info.AssignedAreaName = "VIP";
            info.AssignedTableCodes.Add("VIP-01");
            return Wrap(info);
        }

        public override AsyncUnaryCall<ReservationInfo> CheckInAsync(ReservationIdRequest request, CallOptions options)
        {
            return Wrap(Build("CheckedIn"));
        }

        private ReservationInfo Build(string status)
        {
            var info = new ReservationInfo
            {
                ReservationId = reservationId.ToString(),
                RestaurantId = restaurantId.ToString(),
                RestaurantName = "Sen Viet",
                ContactName = "A",
                Phone = "0900000000",
                PartySize = 4,
                StartAt = DateTimeOffset.UtcNow.AddHours(2).ToString("O"),
                EndAt = DateTimeOffset.UtcNow.AddHours(4).ToString("O"),
                Status = status,
                TableSessionId = sessionId.ToString()
            };
            if (customerId.HasValue)
            {
                info.CustomerUserRef = customerId.Value.ToString();
            }

            return info;
        }

        private static AsyncUnaryCall<T> Wrap<T>(T value)
        {
            return new AsyncUnaryCall<T>(
                Task.FromResult(value),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeCashHandoverGrpcClient(Guid restaurantId, Guid paymentId, Guid billId)
        : CashHandoverGrpc.CashHandoverGrpcClient
    {
        public override AsyncUnaryCall<CashHandoverReply> CreateAsync(CreateCashHandoverRequest request, CallOptions options)
        {
            return Wrap(new CashHandoverReply
            {
                Created = true,
                Handover = Build("PendingCashHandover")
            });
        }

        public override AsyncUnaryCall<CashHandoverInfo> ConfirmAsync(ConfirmCashHandoverRequest request, CallOptions options)
        {
            return Wrap(Build("Paid"));
        }

        private CashHandoverInfo Build(string status)
        {
            return new CashHandoverInfo
            {
                PaymentId = paymentId.ToString(),
                BillId = billId.ToString(),
                RestaurantId = restaurantId.ToString(),
                CashRegisterId = Guid.NewGuid().ToString(),
                CashShiftId = Guid.NewGuid().ToString(),
                WaiterUserRef = Guid.NewGuid().ToString(),
                Amount = "100000",
                CashReceived = "100000",
                ChangeAmount = "0",
                Status = status,
                PaymentStatus = "Paid",
                CollectedAt = DateTimeOffset.UtcNow.ToString("O")
            };
        }

        private static AsyncUnaryCall<T> Wrap<T>(T value)
        {
            return new AsyncUnaryCall<T>(
                Task.FromResult(value),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class RecordingCustomerReservationPublisher : ICustomerReservationRealtimePublisher
    {
        public List<CustomerReservationRealtimeEvent> Events { get; } = [];

        public Task PublishReservationUpdatedAsync(CustomerReservationRealtimeEvent payload, CancellationToken ct)
        {
            Events.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingNotificationHubContext : IHubContext<NotificationHub>
    {
        private readonly RecordingHubClients _clients = new();

        public List<(string GroupName, string Method, object?[] Args)> Sent => _clients.Sent;

        public IHubClients Clients => _clients;

        public IGroupManager Groups => throw new NotImplementedException();
    }

    private sealed class RecordingHubContext : IHubContext<RestaurantStaffHub>
    {
        private readonly RecordingHubClients _clients = new();

        public List<(string GroupName, string Method, object?[] Args)> Sent => _clients.Sent;

        public IHubClients Clients => _clients;

        public IGroupManager Groups => throw new NotImplementedException();
    }

    private sealed class RecordingHubClients : IHubClients
    {
        public List<(string GroupName, string Method, object?[] Args)> Sent { get; } = [];

        public IClientProxy All => throw new NotImplementedException();

        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();

        public IClientProxy Client(string connectionId) => throw new NotImplementedException();

        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotImplementedException();

        public IClientProxy Group(string groupName) => new RecordingClientProxy(groupName, Sent);

        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();

        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotImplementedException();

        public IClientProxy User(string userId) => throw new NotImplementedException();

        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotImplementedException();
    }

    private sealed class RecordingClientProxy(
        string groupName,
        List<(string GroupName, string Method, object?[] Args)> sent) : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            sent.Add((groupName, method, args));
            return Task.CompletedTask;
        }
    }
}

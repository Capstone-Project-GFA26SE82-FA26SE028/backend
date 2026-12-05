using System.Text.Json;
using ApiGateway.Controllers.Billing;
using ApiGateway.Controllers.Ordering;
using ApiGateway.DTOs.Billing;
using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Billing;
using Backend.Contracts.Ordering;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Restaurant.Tests;

public sealed class CashierRealtimeTests
{
    [Fact]
    public async Task RestaurantStaffRealtimePublisherSendsCashierUpdatedToRestaurantGroup()
    {
        var restaurantId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var hubContext = new RecordingHubContext();
        var publisher = new RestaurantStaffRealtimePublisher(
            hubContext,
            NullLogger<RestaurantStaffRealtimePublisher>.Instance);

        await publisher.PublishCashierUpdatedAsync(new RestaurantStaffRealtimeEvent
        {
            RestaurantId = restaurantId,
            Scope = "billing",
            Action = "payos_webhook",
            BillId = billId,
            PaymentId = paymentId
        }, CancellationToken.None);

        Assert.Single(hubContext.Sent);
        var (groupName, method, arg) = hubContext.Sent[0];
        Assert.Equal(RestaurantStaffHub.RestaurantGroup(restaurantId), groupName);
        Assert.Equal("CashierUpdated", method);
        var payload = Assert.IsType<RestaurantStaffRealtimeEvent>(arg);
        Assert.Equal("billing", payload.Scope);
        Assert.Equal("payos_webhook", payload.Action);
        Assert.Equal(billId, payload.BillId);
        Assert.Equal(paymentId, payload.PaymentId);
    }

    [Fact]
    public async Task PaymentWebhookAndTakeawayOrderControllersPublishCashierTakeawayAndBillingEvents()
    {
        var restaurantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        var staffPublisher = new RecordingStaffPublisher();
        var takeawayPublisher = new RecordingTakeawayPublisher();

        var webhookController = new PaymentWebhookController(
            new FakePaymentWebhookGrpcClient(orderId, restaurantId, customerId, billId, paymentId),
            Options.Create(new PayOsGatewaySettings { TimeoutSeconds = 10 }),
            takeawayPublisher,
            staffPublisher)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        using var takeawayDoc = JsonDocument.Parse("{\"data\":{\"orderCode\":1001}}");
        await webhookController.Process(takeawayDoc.RootElement, CancellationToken.None, restaurantId);

        using var billingDoc = JsonDocument.Parse("{\"data\":{\"orderCode\":2002}}");
        await webhookController.Process(billingDoc.RootElement, CancellationToken.None, restaurantId);

        var takeawayController = new TakeawayOrderController(
            new FakeOrderGrpcClient(),
            takeawayPublisher,
            Options.Create(new OrderingClientSettings { TimeoutSeconds = 10 }),
            staffPublisher)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        await takeawayController.SaveRefundAccount(
            restaurantId,
            orderId,
            new RefundAccountDTO { BankName = "VCB", AccountNumber = "123456", AccountHolder = "Nguyen Van A" },
            CancellationToken.None);

        Assert.Single(takeawayPublisher.Events);
        Assert.Equal(3, staffPublisher.CashierEvents.Count);

        Assert.Equal("takeaway", staffPublisher.CashierEvents[0].Scope);
        Assert.Equal("payment_updated", staffPublisher.CashierEvents[0].Action);
        Assert.Equal(orderId, staffPublisher.CashierEvents[0].OrderId);

        Assert.Equal("billing", staffPublisher.CashierEvents[1].Scope);
        Assert.Equal("payos_webhook", staffPublisher.CashierEvents[1].Action);
        Assert.Equal(billId, staffPublisher.CashierEvents[1].BillId);
        Assert.Equal(paymentId, staffPublisher.CashierEvents[1].PaymentId);

        Assert.Equal("takeaway", staffPublisher.CashierEvents[2].Scope);
        Assert.Equal("refund_account_saved", staffPublisher.CashierEvents[2].Action);
        Assert.Equal(orderId, staffPublisher.CashierEvents[2].OrderId);
    }

    [Fact]
    public async Task BillingAndShiftControllersPublishCashierUpdatedEvents()
    {
        var restaurantId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var checkoutId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var registerId = Guid.NewGuid();
        var shiftId = Guid.NewGuid();
        var staffPublisher = new RecordingStaffPublisher();

        var billingSettings = Options.Create(new BillingClientSettings { TimeoutSeconds = 10 });
        DefaultHttpContext AuthorizedContext()
        {
            var context = new DefaultHttpContext();
            context.Request.Headers.Authorization = "Bearer cashier-token";
            return context;
        }

        var prepController = new BillPreparationController(
            new FakeBillCheckoutGrpcClient(restaurantId, billId, checkoutId, sessionId),
            billingSettings,
            staffPublisher)
        {
            ControllerContext = new ControllerContext { HttpContext = AuthorizedContext() }
        };
        await prepController.PrepareAtCounter(sessionId, checkoutId, CancellationToken.None);

        var paymentController = new PaymentController(
            new FakePaymentGrpcClient(restaurantId, billId, paymentId, checkoutId, shiftId, registerId),
            billingSettings,
            staffPublisher)
        {
            ControllerContext = new ControllerContext { HttpContext = AuthorizedContext() }
        };
        await paymentController.PayCash(
            billId,
            new CreateCashPaymentDTO { CheckoutId = checkoutId, CashShiftId = shiftId, CashReceived = 50000 },
            "idem-cash-1",
            CancellationToken.None);

        var payOsController = new PayOsPaymentController(
            new FakePayOsPaymentGrpcClient(restaurantId, billId, paymentId, shiftId),
            Options.Create(new PayOsGatewaySettings { TimeoutSeconds = 10 }),
            staffPublisher)
        {
            ControllerContext = new ControllerContext { HttpContext = AuthorizedContext() }
        };
        await payOsController.Reconcile(paymentId, CancellationToken.None);

        var billController = new BillController(
            new FakeBillGrpcClient(restaurantId, billId),
            billingSettings,
            staffPublisher)
        {
            ControllerContext = new ControllerContext { HttpContext = AuthorizedContext() }
        };
        await billController.ApplyVoucher(billId, new ApplyVoucherDTO { VoucherCode = "SALE10" }, CancellationToken.None);

        var shiftController = new CashShiftController(
            new FakeCashShiftGrpcClient(restaurantId, shiftId, registerId),
            billingSettings,
            staffPublisher)
        {
            ControllerContext = new ControllerContext { HttpContext = AuthorizedContext() }
        };
        await shiftController.OpenDefault(restaurantId, new OpenCashShiftDTO { OpeningCash = 100000 }, CancellationToken.None);

        Assert.Equal(
            ["bill_prepared_at_counter", "cash_paid", "payos_reconciled", "voucher_applied", "shift_opened"],
            staffPublisher.CashierEvents.Select(e => e.Action).ToArray());
        Assert.Equal(["billing", "billing", "billing", "billing", "shifts"], staffPublisher.CashierEvents.Select(e => e.Scope).ToArray());
        Assert.Equal(billId, staffPublisher.CashierEvents[0].BillId);
        Assert.Equal(paymentId, staffPublisher.CashierEvents[1].PaymentId);
        Assert.Equal(paymentId, staffPublisher.CashierEvents[2].PaymentId);
    }

    private sealed class RecordingStaffPublisher : IRestaurantStaffRealtimePublisher
    {
        public List<RestaurantStaffRealtimeEvent> WaiterEvents { get; } = [];
        public List<RestaurantStaffRealtimeEvent> CashierEvents { get; } = [];

        public Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            WaiterEvents.Add(payload);
            return Task.CompletedTask;
        }

        public Task PublishCashierUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            CashierEvents.Add(payload);
            return Task.CompletedTask;
        }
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

    private sealed class FakePaymentWebhookGrpcClient(
        Guid orderId,
        Guid restaurantId,
        Guid customerId,
        Guid billId,
        Guid paymentId) : PaymentWebhookGrpc.PaymentWebhookGrpcClient
    {
        private int _calls;

        public override AsyncUnaryCall<PaymentWebhookReply> ProcessAsync(PaymentWebhookRequest request, CallOptions options)
        {
            _calls++;
            var reply = new PaymentWebhookReply { Received = true };
            if (_calls == 1)
            {
                reply.TakeawayOrderId = orderId.ToString();
                reply.TakeawayRestaurantId = restaurantId.ToString();
                reply.TakeawayCustomerId = customerId.ToString();
            }
            else
            {
                reply.BillingRestaurantId = restaurantId.ToString();
                reply.BillingBillId = billId.ToString();
                reply.BillingPaymentId = paymentId.ToString();
            }

            return Unary(reply);
        }
    }

    private sealed class FakeOrderGrpcClient : OrderGrpc.OrderGrpcClient
    {
        public override AsyncUnaryCall<RefundAccountInfo> SaveRefundAccountAsync(RefundAccountRequest request, CallOptions options)
        {
            return Unary(new RefundAccountInfo
            {
                Submitted = true,
                BankName = request.BankName,
                AccountNumber = request.AccountNumber,
                AccountHolder = request.AccountHolder
            });
        }
    }

    private sealed class FakeBillCheckoutGrpcClient(Guid restaurantId, Guid billId, Guid checkoutId, Guid sessionId)
        : BillCheckoutGrpc.BillCheckoutGrpcClient
    {
        public override AsyncUnaryCall<PreparedBillInfo> PrepareAtCounterAsync(BillCheckoutRequest request, CallOptions options)
        {
            return Unary(new PreparedBillInfo
            {
                CheckoutId = checkoutId.ToString(),
                TableSessionId = sessionId.ToString(),
                CheckoutStatus = "Prepared",
                Bill = FakeBill(restaurantId, billId),
                PreparedByRef = Guid.NewGuid().ToString(),
                PreparedAt = DateTimeOffset.UtcNow.ToString("O")
            });
        }
    }

    private sealed class FakePaymentGrpcClient(
        Guid restaurantId,
        Guid billId,
        Guid paymentId,
        Guid checkoutId,
        Guid shiftId,
        Guid registerId) : PaymentGrpc.PaymentGrpcClient
    {
        public override AsyncUnaryCall<CashPaymentReply> PayCashAsync(PayCashRequest request, CallOptions options)
        {
            return Unary(new CashPaymentReply
            {
                Created = true,
                Payment = new PaymentInfo
                {
                    PaymentId = paymentId.ToString(),
                    BillId = billId.ToString(),
                    BillNumber = "B-001",
                    RestaurantId = restaurantId.ToString(),
                    CheckoutId = checkoutId.ToString(),
                    CashShiftId = shiftId.ToString(),
                    CashRegisterId = registerId.ToString(),
                    MethodCode = "Cash",
                    Status = "Paid",
                    Currency = "VND",
                    Amount = "50000",
                    CashReceived = "50000",
                    ChangeAmount = "0",
                    ConfirmedByRef = Guid.NewGuid().ToString(),
                    PaidAt = DateTimeOffset.UtcNow.ToString("O"),
                    CashMovementId = Guid.NewGuid().ToString()
                }
            });
        }
    }

    private sealed class FakePayOsPaymentGrpcClient(Guid restaurantId, Guid billId, Guid paymentId, Guid shiftId)
        : PayOsPaymentGrpc.PayOsPaymentGrpcClient
    {
        public override AsyncUnaryCall<PayOsPaymentInfo> ReconcileAsync(PaymentIdRequest request, CallOptions options)
        {
            return Unary(new PayOsPaymentInfo
            {
                PaymentId = paymentId.ToString(),
                BillId = billId.ToString(),
                CashShiftId = shiftId.ToString(),
                RestaurantId = restaurantId.ToString(),
                Status = "Paid",
                Amount = "50000",
                IsVerifiedZero = false,
                RequiresReview = false,
                LinkDetailsAvailable = true
            });
        }
    }

    private sealed class FakeBillGrpcClient(Guid restaurantId, Guid billId) : BillGrpc.BillGrpcClient
    {
        public override AsyncUnaryCall<BillInfo> ApplyVoucherAsync(ApplyVoucherRequest request, CallOptions options)
            => Unary(FakeBill(restaurantId, billId));
    }

    private sealed class FakeCashShiftGrpcClient(Guid restaurantId, Guid shiftId, Guid registerId)
        : CashShiftGrpc.CashShiftGrpcClient
    {
        public override AsyncUnaryCall<CashShiftInfo> OpenDefaultAsync(OpenDefaultCashShiftRequest request, CallOptions options)
        {
            return Unary(new CashShiftInfo
            {
                CashShiftId = shiftId.ToString(),
                CashRegisterId = registerId.ToString(),
                RestaurantId = restaurantId.ToString(),
                CashierUserRef = Guid.NewGuid().ToString(),
                OpeningCash = "100000",
                OpenedAt = DateTimeOffset.UtcNow.ToString("O"),
                Status = "Open"
            });
        }
    }

    private static BillInfo FakeBill(Guid restaurantId, Guid billId) => new()
    {
        BillId = billId.ToString(),
        RestaurantId = restaurantId.ToString(),
        BillNumber = "B-001",
        Status = "Prepared",
        Currency = "VND",
        SubTotal = "50000",
        DiscountAmount = "0",
        VatRateSnapshot = "0",
        ServiceRateSnapshot = "0",
        VatAmount = "0",
        ServiceAmount = "0",
        TotalAmount = "50000",
        RoundingAdjustment = "0",
        Version = "v1",
        HasCompleteCogs = true,
        SourceStatus = "Synced"
    };

    private sealed class RecordingHubContext : IHubContext<RestaurantStaffHub>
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

extern alias Gateway;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Billing.API.GrpcServices;
using Billing.BLL.Implements;
using Billing.BLL.Interfaces;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Implements;
using Billing.DAL.Models;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shared.Persistence.RestaurantIsolation;
using Shared.Persistence.UnitOfWorks;
using CustomerWire = Gateway::Backend.Contracts.Customer;
using Wire = Gateway::Backend.Contracts.Billing;

namespace Billing.Tests;

public sealed class GuestReceiptTests
{
    [Fact]
    public async Task CashPaidBillReturnsReceiptWithOrdersAndAllowsFeedbackAccessAfterSessionClose()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create(withHandover: true);
        var (paid, _) = await fixture.Pay(300);
        Assert.Equal(PaymentStatuses.Paid, paid.Status);

        var orderRef = fixture.Core.Source.Value.Items.Single().Item.OrderId;
        var feedback = new FakeFeedbackClient();
        var service = MakeService(fixture.Db, feedback);
        var access = new GuestReceiptAccessDTO(
            fixture.Core.Source.Value.TableSessionId,
            fixture.Bill.RestaurantId,
            "Closed",
            DateTimeOffset.UtcNow,
            null);

        var receipt = await service.GetReceipt(access, default);
        Assert.Equal(fixture.Bill.BillNumber, receipt.BillNumber);
        Assert.Equal("Closed", receipt.SessionStatus);
        Assert.Equal("Paid", receipt.Status);
        Assert.Equal(fixture.Bill.TotalAmount, receipt.AmountPaid);
        Assert.Equal("Cash", receipt.PaymentMethod);
        Assert.Equal(["Cash"], receipt.PaymentMethods);
        Assert.Equal(paid.PaidAt, receipt.PaidAt);
        var item = Assert.Single(receipt.Items);
        Assert.Equal(orderRef, item.OrderRef);
        Assert.Equal(fixture.Core.Source.Value.Items.Single().OrderItemId, item.OrderItemRef);
        var order = Assert.Single(receipt.Orders);
        Assert.Equal(orderRef, order.OrderRef);
        Assert.False(order.HasFeedback);

        var token = await service.CreateFeedbackAccess(access, orderRef, default);
        Assert.Equal(orderRef, token.OrderRef);
        Assert.Equal(64, token.AccessToken.Length);
        Assert.True(token.ExpiresAt > DateTimeOffset.UtcNow.AddDays(6));

        var foreignOrderError = await Assert.ThrowsAsync<BillingException>(
            () => service.CreateFeedbackAccess(access, Guid.NewGuid(), default));
        Assert.Equal(403, foreignOrderError.StatusCode);

        // Simulate submitted feedback and confirm receipt reflects hasFeedback=true and duplicate access returns 409.
        var feedbackId = Guid.NewGuid();
        var submittedAt = DateTimeOffset.UtcNow;
        feedback.Reviewed[orderRef] = new GuestFeedbackOrderStatusDTO(orderRef, true, feedbackId, submittedAt);

        var updatedReceipt = await service.GetReceipt(access, default);
        var updatedOrder = Assert.Single(updatedReceipt.Orders);
        Assert.True(updatedOrder.HasFeedback);
        Assert.Equal(feedbackId, updatedOrder.FeedbackId);
        Assert.Equal(submittedAt, updatedOrder.SubmittedAt);

        var duplicateError = await Assert.ThrowsAsync<BillingException>(
            () => service.CreateFeedbackAccess(access, orderRef, default));
        Assert.Equal(409, duplicateError.StatusCode);
        Assert.Equal("AlreadyReviewed", duplicateError.Code);
    }

    [Fact]
    public async Task PayOsPaidBillReturnsBankTransferReceiptAfterSessionClose()
    {
        await using var fixture = await PayOsPaymentServiceTests.Fixture.Create();
        var created = await fixture.CreatePayment();
        fixture.Provider.Settle(232);
        var paid = await fixture.Service.Reconcile(created.Payment.PaymentId, default);
        Assert.Equal(PaymentStatuses.Paid, paid.Status);

        var service = MakeService(fixture.Core.Db, new FakeFeedbackClient());
        var access = new GuestReceiptAccessDTO(
            fixture.Core.Core.Source.Value.TableSessionId,
            fixture.Core.Bill.RestaurantId,
            "Closed",
            DateTimeOffset.UtcNow,
            null);

        var receipt = await service.GetReceipt(access, default);
        Assert.Equal("BankTransfer", receipt.PaymentMethod);
        Assert.Equal(["BankTransfer"], receipt.PaymentMethods);
        Assert.Equal(232m, receipt.AmountPaid);
        Assert.Equal(paid.PaidAt, receipt.PaidAt);
        Assert.Single(receipt.Orders);
    }

    [Fact]
    public async Task SplitCollectionPaidBillReturnsMixedMethodsAndFullAmountPaid()
    {
        await using var fixture = await CollectionPaymentTests.Create(quantity: 2);
        var draftService = new PaymentCollectionService(new PaymentCollectionRepository(fixture.Db),
            new BillRepository(fixture.Db), new PaymentRepository(fixture.Db), new CashShiftRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, fixture.Core.Service, TimeProvider.System);
        var line = await fixture.Db.BillLines.SingleAsync();
        var first = await draftService.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(), new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            Items =
            [
                new SponsoredItemSelection
                {
                    BillId = fixture.Bill.BillId,
                    BillLineId = line.BillLineId,
                    Quantity = 1
                }
            ]
        }, default);

        var provider = new PayOsPaymentServiceTests.FakeProvider();
        var collectionPayments = CollectionPaymentTests.Make(fixture, provider);
        await collectionPayments.PayCash(fixture.Bill.RestaurantId, first.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId,
                CashReceived = 1000
            }, default);

        var service = MakeService(fixture.Db, new FakeFeedbackClient());
        var access = new GuestReceiptAccessDTO(
            fixture.Core.Source.Value.TableSessionId,
            fixture.Bill.RestaurantId,
            "Open",
            null,
            null);

        // Partial payment is not fully settled yet.
        var partialError = await Assert.ThrowsAsync<BillingException>(() => service.GetReceipt(access, default));
        Assert.Equal(409, partialError.StatusCode);
        Assert.Equal("BillNotPaid", partialError.Code);

        var remaining = await CollectionPaymentTests.Draft(fixture);
        await collectionPayments.CreatePayOs(fixture.Bill.RestaurantId, remaining.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId
            }, default);
        provider.Settle((long)remaining.Preview.Amount.TotalAmount);
        await collectionPayments.Reconcile(fixture.Bill.RestaurantId, remaining.PaymentCollectionId, false, default);

        var receipt = await service.GetReceipt(access, default);
        Assert.Equal(fixture.Bill.TotalAmount, receipt.AmountPaid);
        Assert.Equal("Mixed", receipt.PaymentMethod);
        Assert.Equal(["Cash", "BankTransfer"], receipt.PaymentMethods);
        Assert.Equal(2, receipt.Payments.Count);
    }

    [Fact]
    public async Task UnpaidBillRejectsReceiptAndFeedbackAccessWithBillNotPaid()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create();
        var orderRef = fixture.Core.Source.Value.Items.Single().Item.OrderId;
        var service = MakeService(fixture.Db, new FakeFeedbackClient());
        var access = new GuestReceiptAccessDTO(
            fixture.Core.Source.Value.TableSessionId,
            fixture.Bill.RestaurantId,
            "Open",
            null,
            null);

        var receiptError = await Assert.ThrowsAsync<BillingException>(() => service.GetReceipt(access, default));
        Assert.Equal(409, receiptError.StatusCode);
        Assert.Equal("BillNotPaid", receiptError.Code);

        var feedbackError = await Assert.ThrowsAsync<BillingException>(() => service.CreateFeedbackAccess(access, orderRef, default));
        Assert.Equal(409, feedbackError.StatusCode);
        Assert.Equal("BillNotPaid", feedbackError.Code);
    }

    [Fact]
    public async Task GatewayReceiptControllerEnforcesMatchingSessionCookieAndMapsReceiptAndFeedbackAccess()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create(withHandover: true);
        await fixture.Pay(300);

        var sessionId = fixture.Core.Source.Value.TableSessionId;
        var orderRef = fixture.Core.Source.Value.Items.Single().Item.OrderId;
        var validToken = new string('a', 64);
        var feedback = new FakeFeedbackClient();

        var billingBuilder = WebApplication.CreateBuilder();
        billingBuilder.WebHost.UseTestServer();
        billingBuilder.Services.AddGrpc(options => options.Interceptors.Add<BillingInterceptor>());
        billingBuilder.Services.AddScoped<RestaurantDataScope>();
        billingBuilder.Services.AddSingleton<IGuestReceiptAccessClient>(new FakeReceiptAccessClient(
            sessionId, fixture.Bill.RestaurantId, validToken, "Closed"));
        billingBuilder.Services.AddSingleton<IGuestReceiptService>(MakeService(fixture.Db, feedback));
        await using var billing = billingBuilder.Build();
        billing.MapGrpcService<GuestReceiptGrpcService>();
        await billing.StartAsync();

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = billing.GetTestServer().CreateHandler()
        });

        var gatewayBuilder = WebApplication.CreateBuilder();
        gatewayBuilder.WebHost.UseTestServer();
        gatewayBuilder.Services.AddControllers().AddApplicationPart(typeof(Gateway::ApiGateway.ApiAssembly).Assembly);
        gatewayBuilder.Services.Configure<Gateway::ApiGateway.Settings.BillingClientSettings>(options =>
        {
            options.TimeoutSeconds = 15;
        });
        gatewayBuilder.Services.AddSingleton(new Wire.GuestReceiptGrpc.GuestReceiptGrpcClient(channel));
        await using var gateway = gatewayBuilder.Build();
        gateway.MapControllers();
        await gateway.StartAsync();
        using var client = gateway.GetTestClient();

        var receiptUrl = $"/api/table-sessions/{sessionId}/receipt";
        var feedbackUrl = $"{receiptUrl}/orders/{orderRef}/feedback-access";

        // Missing cookie -> 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(receiptUrl)).StatusCode);

        // Cookie from a different session -> 401
        using (var wrongCookieRequest = new HttpRequestMessage(HttpMethod.Get, receiptUrl))
        {
            wrongCookieRequest.Headers.Add("Cookie", $"guest_access_{Guid.NewGuid():N}={validToken}");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(wrongCookieRequest)).StatusCode);
        }

        // Valid session cookie works even when session is Closed.
        client.DefaultRequestHeaders.Add("Cookie", $"guest_access_{sessionId:N}={validToken}");
        using var receiptResponse = await client.GetAsync(receiptUrl);
        Assert.Equal(HttpStatusCode.OK, receiptResponse.StatusCode);
        using var receiptJson = JsonDocument.Parse(await receiptResponse.Content.ReadAsStringAsync());
        var receiptResult = receiptJson.RootElement.GetProperty("result");
        Assert.Equal(fixture.Bill.BillNumber, receiptResult.GetProperty("billNumber").GetString());
        Assert.Equal("Closed", receiptResult.GetProperty("sessionStatus").GetString());
        Assert.Equal("Cash", receiptResult.GetProperty("paymentMethod").GetString());
        Assert.Equal(fixture.Bill.TotalAmount, receiptResult.GetProperty("amountPaid").GetDecimal());
        Assert.Equal(orderRef, receiptResult.GetProperty("orders")[0].GetProperty("orderRef").GetGuid());
        Assert.False(receiptResult.GetProperty("orders")[0].GetProperty("hasFeedback").GetBoolean());

        // Issue time-limited feedback access token.
        using var accessResponse = await client.PostAsync(feedbackUrl, null);
        Assert.Equal(HttpStatusCode.OK, accessResponse.StatusCode);
        using var accessJson = JsonDocument.Parse(await accessResponse.Content.ReadAsStringAsync());
        var accessResult = accessJson.RootElement.GetProperty("result");
        Assert.Equal(orderRef, accessResult.GetProperty("orderRef").GetGuid());
        Assert.Equal(64, accessResult.GetProperty("accessToken").GetString()!.Length);
        Assert.True(accessResult.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);

        // Duplicate feedback access after review -> 409 AlreadyReviewed.
        feedback.Reviewed[orderRef] = new GuestFeedbackOrderStatusDTO(orderRef, true, Guid.NewGuid(), DateTimeOffset.UtcNow);
        using var duplicateResponse = await client.PostAsync(feedbackUrl, null);
        Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
        using var duplicateJson = JsonDocument.Parse(await duplicateResponse.Content.ReadAsStringAsync());
        Assert.Equal("AlreadyReviewed", duplicateJson.RootElement.GetProperty("result").GetProperty("status").GetString());
    }

    [Fact]
    public async Task PostFeedbacksForWalkInGuestReturns201WithNullCustomerFields()
    {
        var orderRef = Guid.NewGuid();
        var itemRef = Guid.NewGuid();
        var feedbackId = Guid.NewGuid();
        var submittedAt = new DateTimeOffset(2026, 12, 2, 8, 15, 0, TimeSpan.Zero);

        var gatewayBuilder = WebApplication.CreateBuilder();
        gatewayBuilder.WebHost.UseTestServer();
        gatewayBuilder.Services.AddControllers().AddApplicationPart(typeof(Gateway::ApiGateway.ApiAssembly).Assembly);
        gatewayBuilder.Services.AddSingleton(new CustomerWire.FeedbackGrpc.FeedbackGrpcClient(
            new BillingUnaryInvoker((method, value, _) =>
            {
                Assert.EndsWith("/Submit", method);
                var request = Assert.IsType<CustomerWire.SubmitFeedbackRequest>(value);
                Assert.Equal(orderRef.ToString(), request.OrderRef);
                Assert.False(request.HasCustomerId);
                Assert.False(request.HasComment);
                var reply = new CustomerWire.FeedbackInfo
                {
                    FeedbackId = feedbackId.ToString(),
                    OrderRef = orderRef.ToString(),
                    Star = 5,
                    SubmittedAt = submittedAt.ToString("O")
                };
                reply.Items.Add(new CustomerWire.FeedbackItemInfo
                {
                    OrderItemRef = itemRef.ToString(),
                    Star = 5
                });
                return reply;
            })));
        await using var gateway = gatewayBuilder.Build();
        gateway.MapControllers();
        await gateway.StartAsync();
        using var client = gateway.GetTestClient();

        using var response = await client.PostAsJsonAsync("/api/feedbacks", new
        {
            orderRef,
            accessToken = new string('a', 64),
            star = 5,
            items = new[]
            {
                new
                {
                    orderItemRef = itemRef,
                    star = 5
                }
            }
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(201, json.RootElement.GetProperty("statusCode").GetInt32());
        var result = json.RootElement.GetProperty("result");
        Assert.Equal(feedbackId.ToString(), result.GetProperty("feedbackId").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("customerId").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("customerName").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("comment").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("items")[0].GetProperty("comment").ValueKind);
    }

    private static GuestReceiptService MakeService(BillingDbContext db, IGuestFeedbackClient feedback)
    {
        return new GuestReceiptService(
            new BillRepository(db),
            feedback,
            Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }));
    }

    private sealed class FakeReceiptAccessClient(
        Guid expectedSessionId,
        Guid restaurantId,
        string expectedToken,
        string sessionStatus) : IGuestReceiptAccessClient
    {
        public Task<GuestReceiptAccessDTO> VerifyAsync(Guid sessionId, string guestToken, CancellationToken ct)
        {
            if (sessionId != expectedSessionId || !string.Equals(guestToken, expectedToken, StringComparison.Ordinal))
            {
                throw new BillingException(401, "Quyền xem hóa đơn của phiên bàn không hợp lệ.");
            }

            return Task.FromResult(new GuestReceiptAccessDTO(
                sessionId,
                restaurantId,
                sessionStatus,
                sessionStatus == "Closed" ? DateTimeOffset.UtcNow : null,
                null));
        }
    }

    private sealed class FakeFeedbackClient : IGuestFeedbackClient
    {
        public Dictionary<Guid, GuestFeedbackOrderStatusDTO> Reviewed { get; } = [];

        public Task<IReadOnlyDictionary<Guid, GuestFeedbackOrderStatusDTO>> GetOrderStatusesAsync(
            Guid restaurantId,
            IReadOnlyList<Guid> orderRefs,
            CancellationToken ct)
        {
            IReadOnlyDictionary<Guid, GuestFeedbackOrderStatusDTO> result = orderRefs
                .Distinct()
                .ToDictionary(
                    id => id,
                    id => Reviewed.TryGetValue(id, out var status)
                        ? status
                        : new GuestFeedbackOrderStatusDTO(id, false, null, null));
            return Task.FromResult(result);
        }

        public Task<GuestFeedbackAccessDTO> CreateAccessAsync(Guid restaurantId, Guid orderRef, CancellationToken ct)
        {
            if (Reviewed.TryGetValue(orderRef, out var status) && status.HasFeedback)
            {
                throw new BillingException(409, "Đơn hàng này đã được gửi đánh giá.", "AlreadyReviewed");
            }

            return Task.FromResult(new GuestFeedbackAccessDTO(
                orderRef,
                new string('f', 64),
                DateTimeOffset.UtcNow.AddDays(7)));
        }
    }
}

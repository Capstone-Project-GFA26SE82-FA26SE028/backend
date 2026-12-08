extern alias Gateway;

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wire = Gateway::Backend.Contracts.Billing;

namespace Billing.Tests;

public sealed class BillCheckoutGatewayTests
{
    [Fact]
    public async Task GuestCheckoutForwardsOnlyMatchingSessionCookieAndStableRequestId()
    {
        var session = Guid.NewGuid();
        var id = Guid.NewGuid();
        await using var app = await Start(new BillingUnaryInvoker((method, value, _) =>
        {
            Assert.EndsWith("/Request", method);
            var request = Assert.IsType<Wire.BillCheckoutRequest>(value);
            Assert.Equal(session.ToString(), request.TableSessionId);
            Assert.Equal(id.ToString(), request.CheckoutId);
            Assert.Equal("verified-by-backend", request.GuestToken);
            return new Wire.BillCheckoutInfo
            {
                CheckoutId = id.ToString(),
                TableSessionId = session.ToString(),
                Status = "WaitingConfirmation"
            };
        }));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("Cookie", $"guest_access_{session:N}=verified-by-backend; guest_access_{Guid.NewGuid():N}=other-session");
        client.DefaultRequestHeaders.Add("Idempotency-Key", id.ToString());
        using var response = await client.PostAsync($"/api/table-sessions/{session}/checkout", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("result").GetProperty("orderingReopened").GetBoolean());
    }

    [Fact]
    public async Task InvalidRequestIdIsRejectedBeforeCallingBackend()
    {
        await using var app = await Start(new BillingUnaryInvoker((_, _, _) => throw new InvalidOperationException("Must not call.")));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", "not-a-guid");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/table-sessions/{Guid.NewGuid()}/checkout", null)).StatusCode);
    }

    [Fact]
    public async Task RecallEndpointMapsPreparedStateWithoutPresentedAtAndForwardsBillingErrorCode()
    {
        var session = Guid.NewGuid();
        var checkoutId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var preparedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var call = 0;
        await using var app = await Start(new BillingUnaryInvoker((method, value, _) =>
        {
            Assert.EndsWith("/Recall", method);
            var request = Assert.IsType<Wire.BillCheckoutRequest>(value);
            Assert.Equal(session.ToString(), request.TableSessionId);
            Assert.Equal(checkoutId.ToString(), request.CheckoutId);
            call++;
            if (call == 2)
            {
                throw new RpcException(new Status(StatusCode.AlreadyExists, "Chờ đối soát PayOS. Chưa thể thu hồi phiếu."),
                    new Metadata
                    {
                        { "billing-error-code", "PendingReconciliation" }
                    });
            }

            return new Wire.PreparedBillInfo
            {
                CheckoutId = checkoutId.ToString(),
                TableSessionId = session.ToString(),
                CheckoutStatus = "Prepared",
                PreparedByRef = Guid.NewGuid().ToString(),
                PreparedAt = preparedAt.ToString("O"),
                Bill = new Wire.BillInfo
                {
                    BillId = billId.ToString(),
                    RestaurantId = Guid.NewGuid().ToString(),
                    BillNumber = "BILL-001",
                    Status = "Unpaid",
                    Currency = "VND",
                    SubTotal = "100000",
                    DiscountAmount = "0",
                    VatRateSnapshot = "0.1",
                    ServiceRateSnapshot = "0",
                    VatAmount = "10000",
                    ServiceAmount = "0",
                    TotalAmount = "110000",
                    AmountPaid = "0",
                    RemainingAmount = "110000",
                    RoundingAdjustment = "0",
                    Version = string.Empty,
                    SourceStatus = "Current"
                }
            };
        }));
        using var client = app.GetTestClient();
        var path = $"/api/table-sessions/{session}/checkout/{checkoutId}/recall";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(path, null)).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-cashier");
        using var recalled = await client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.OK, recalled.StatusCode);
        using var recalledJson = JsonDocument.Parse(await recalled.Content.ReadAsStringAsync());
        var result = recalledJson.RootElement.GetProperty("result");
        Assert.Equal("Prepared", result.GetProperty("checkoutStatus").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("presentedAt").ValueKind);

        using var conflict = await client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var conflictJson = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
        Assert.Equal("PendingReconciliation", conflictJson.RootElement.GetProperty("result").GetProperty("status").GetString());
    }

    [Fact]
    public async Task CancelBillEndpointReturnsReleasedAuditAndPreservesConflictAndRetryCodes()
    {
        var session = Guid.NewGuid();
        var checkout = Guid.NewGuid();
        var bill = Guid.NewGuid();
        var calls = 0;
        await using var app = await Start(new BillingUnaryInvoker((method, value, _) =>
        {
            Assert.EndsWith("/CancelBill", method);
            var request = Assert.IsType<Wire.BillCheckoutRequest>(value);
            Assert.Equal(session.ToString(), request.TableSessionId);
            Assert.Equal(checkout.ToString(), request.CheckoutId);
            calls++;
            if (calls > 1)
            {
                throw new RpcException(new Status(calls == 2 ? StatusCode.AlreadyExists : StatusCode.Unavailable,
                    "Cancellation blocked."), new Metadata
                {
                    { "billing-error-code", calls == 2 ? "PendingReconciliation" : "CancellationPending" }
                });
            }

            return new Wire.BillCheckoutInfo
            {
                CheckoutId = checkout.ToString(),
                TableSessionId = session.ToString(),
                BillId = bill.ToString(),
                Status = "Released",
                OrderingReopened = true,
                CanPreview = true
            };
        }));
        using var client = app.GetTestClient();
        var path = $"/api/table-sessions/{session}/checkout/{checkout}/cancel-bill";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(path, null)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-cashier");
        using var response = await client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var result = json.RootElement.GetProperty("result");
        Assert.Equal("Cancelled", result.GetProperty("billStatus").GetString());
        Assert.Equal("Released", result.GetProperty("checkoutStatus").GetString());
        Assert.True(result.GetProperty("canPreview").GetBoolean());
        Assert.Equal(bill.ToString(), result.GetProperty("billId").GetString());
        foreach (var expected in new[]
        {
            (HttpStatusCode.Conflict, "PendingReconciliation"),
            (HttpStatusCode.ServiceUnavailable, "CancellationPending")
        })
        {
            using var failure = await client.PostAsync(path, null);
            Assert.Equal(expected.Item1, failure.StatusCode);
            using var body = JsonDocument.Parse(await failure.Content.ReadAsStringAsync());
            Assert.Equal(expected.Item2, body.RootElement.GetProperty("result").GetProperty("status").GetString());
        }
    }

    private static async Task<WebApplication> Start(CallInvoker invoker)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<Gateway::ApiGateway.Realtime.ITableSessionRealtimePublisher, Gateway::ApiGateway.Realtime.TableSessionRealtimePublisher>();
        builder.Services.AddControllers().AddApplicationPart(typeof(Gateway::ApiGateway.ApiAssembly).Assembly);
        builder.Services.Configure<Gateway::ApiGateway.Settings.OrderingClientSettings>(settings => settings.TimeoutSeconds = 15);
        builder.Services.Configure<Gateway::ApiGateway.Settings.BillingClientSettings>(settings => settings.TimeoutSeconds = 15);
        builder.Services.AddSingleton(new Wire.BillCheckoutGrpc.BillCheckoutGrpcClient(invoker));
        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}

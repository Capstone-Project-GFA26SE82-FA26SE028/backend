extern alias Gateway;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Billing.API.GrpcServices;
using Billing.BLL.Implements;
using Billing.BLL.Interfaces;
using Billing.DAL.Implements;
using Billing.DAL.Models;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Persistence.UnitOfWorks;
using Wire = Gateway::Backend.Contracts.Billing;

namespace Billing.Tests;

public sealed class PaymentCollectionGatewayTests
{
    [Fact]
    public async Task GatewayToGrpcToRepositorySupportsDraftCancellationAndIdempotentCashCollection()
    {
        await using var fixture = await CollectionPaymentTests.Create();
        var service = new PaymentCollectionService(new PaymentCollectionRepository(fixture.Db),
            new BillRepository(fixture.Db), new PaymentRepository(fixture.Db), new CashShiftRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, fixture.Core.Service, TimeProvider.System);
        var billingBuilder = WebApplication.CreateBuilder();
        billingBuilder.WebHost.UseTestServer();
        billingBuilder.Services.AddGrpc(options => options.Interceptors.Add<BillingInterceptor>());
        billingBuilder.Services.AddSingleton<IPaymentCollectionService>(service);
        billingBuilder.Services.AddSingleton<IPaymentCollectionPaymentService>(
            CollectionPaymentTests.Make(fixture, new PayOsPaymentServiceTests.FakeProvider()));
        await using var billing = billingBuilder.Build();
        billing.MapGrpcService<PaymentCollectionGrpcService>();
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
        gatewayBuilder.Services.AddSingleton(new Wire.PaymentCollectionGrpc.PaymentCollectionGrpcClient(channel));
        await using var gateway = gatewayBuilder.Build();
        gateway.MapControllers();
        await gateway.StartAsync();
        using var client = gateway.GetTestClient();
        var path = $"/api/restaurants/{fixture.Bill.RestaurantId}/payment-collections";
        var body = new
        {
            CashShiftId = fixture.ShiftId,
            BillIds = new[] { fixture.Bill.BillId }
        };

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path + "/preview", body)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-cashier");
        using var preview = await client.PostAsJsonAsync(path + "/preview", body);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        using var previewJson = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
        Assert.Equal(fixture.Bill.TotalAmount, previewJson.RootElement.GetProperty("result")
            .GetProperty("amount").GetProperty("totalAmount").GetDecimal());
        Assert.Empty(await fixture.Db.Set<PaymentCollection>().ToListAsync());

        using var nullLine = await client.PostAsJsonAsync(path + "/preview", new
        {
            CashShiftId = fixture.ShiftId,
            Items = new object?[] { null }
        });
        Assert.Equal(HttpStatusCode.BadRequest, nullLine.StatusCode);
        using var missingKey = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var created = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdJson.RootElement.GetProperty("result").GetProperty("paymentCollectionId").GetGuid();
        using var replay = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Single(await fixture.Db.Set<PaymentCollection>().ToListAsync());

        using var detail = await client.GetAsync(path + "/" + id);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var cancelled = await client.PostAsync(path + "/" + id + "/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        using var cancelledJson = JsonDocument.Parse(await cancelled.Content.ReadAsStringAsync());
        Assert.Equal("Cancelled", cancelledJson.RootElement.GetProperty("result").GetProperty("status").GetString());
        Assert.Empty(await fixture.Db.Payments.ToListAsync());
        Assert.Equal("Unpaid", (await fixture.Db.Bills.SingleAsync()).Status);

        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var next = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        using var nextJson = JsonDocument.Parse(await next.Content.ReadAsStringAsync());
        var nextId = nextJson.RootElement.GetProperty("result").GetProperty("paymentCollectionId").GetGuid();
        var cashPath = path + "/" + nextId + "/payments/cash";
        var cash = new
        {
            CashShiftId = fixture.ShiftId,
            CashReceived = 300
        };
        using var paid = await client.PostAsJsonAsync(cashPath, cash);
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        using var paidJson = JsonDocument.Parse(await paid.Content.ReadAsStringAsync());
        Assert.Equal("Paid", paidJson.RootElement.GetProperty("result").GetProperty("status").GetString());
        Assert.Equal(fixture.Bill.TotalAmount, paidJson.RootElement.GetProperty("result").GetProperty("collectedAmount").GetDecimal());
        using var paidAgain = await client.PostAsJsonAsync(cashPath, cash);
        Assert.Equal(HttpStatusCode.OK, paidAgain.StatusCode);
        Assert.Single(await fixture.Db.Payments.ToListAsync());
        using var wrongRestaurant = await client.GetAsync($"/api/restaurants/{Guid.NewGuid()}/payment-collections/{nextId}");
        Assert.Equal(HttpStatusCode.Forbidden, wrongRestaurant.StatusCode);
        Assert.Null((await fixture.Db.BillCheckouts.SingleAsync()).ReleasedAt);
    }
}

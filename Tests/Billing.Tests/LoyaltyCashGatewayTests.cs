extern alias Gateway;

using System.Net;
using System.Net.Http.Json;
using Billing.API.GrpcServices;
using Billing.BLL.Implements;
using Billing.BLL.Interfaces;
using Billing.Common.Constants;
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
using Shared.Persistence.UnitOfWorks;

namespace Billing.Tests;

public sealed class LoyaltyCashGatewayTests
{
    [Fact]
    public async Task CashRestEntryPersistsPaidBillAndLoyaltyWorkTogetherAndReplayDoesNotDuplicate()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create();
        var bill = await fixture.Db.Bills.SingleAsync();
        bill.CustomerRef = Guid.NewGuid();
        var shift = await fixture.Db.CashShifts.SingleAsync();
        var checkout = await fixture.Db.BillCheckouts.SingleAsync();
        var now = DateTime.UtcNow;
        checkout.Status = "Presented";
        checkout.CashRegisterId = shift.CashRegisterId;
        checkout.SubmittedAt = now;
        checkout.PreparedAt = now;
        checkout.PreparedByRef = shift.CashierUserRef;
        checkout.PresentedAt = now;
        fixture.Db.PaymentMethods.Add(new PaymentMethod
        {
            MethodCode = PayOsStates.Method,
            IsEnabled = true
        });
        fixture.Db.Payments.Add(new Payment
        {
            PaymentId = Guid.NewGuid(),
            BillId = bill.BillId,
            CashShiftId = shift.CashShiftId,
            MethodCode = PayOsStates.Method,
            Amount = bill.TotalAmount,
            Status = "Cancelled",
            VerificationSource = PayOsStates.ZeroVerified,
            ProviderPaymentLinkId = "isolated-link",
            ProviderCheckoutUrl = "https://example.test/isolated-payment",
            ProviderQrCode = "000201010212",
            ProviderOrderCode = "123456789",
            IdempotencyKey = $"{PayOsStates.KeyPrefix}1:{checkout.CheckoutId:N}"
        });
        await fixture.Db.SaveChangesAsync();
        var service = new PaymentService(new PaymentRepository(fixture.Db), new BillRepository(fixture.Db),
            new BillCheckoutRepository(fixture.Db), new CashShiftRepository(fixture.Db),
            new CashRegisterRepository(fixture.Db), new CashMovementRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, fixture.Core.Service,
            fixture.Remote, Options.Create(new CashRegisterAccessSettings
            {
                CashierRoleIds = ["cashier"],
                ManagerRoleIds = ["manager"]
            }), Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }), TimeProvider.System, methods: new PaymentMethodRepository(fixture.Db));
        var backendBuilder = WebApplication.CreateBuilder();
        backendBuilder.WebHost.UseTestServer();
        backendBuilder.Services.AddGrpc(options => options.Interceptors.Add<BillingInterceptor>());
        backendBuilder.Services.AddSingleton<IPaymentService>(service);
        await using var backend = backendBuilder.Build();
        backend.MapGrpcService<PaymentGrpcService>();
        await backend.StartAsync();
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = backend.GetTestServer().CreateHandler()
        });
        var gatewayBuilder = WebApplication.CreateBuilder();
        gatewayBuilder.WebHost.UseTestServer();
        gatewayBuilder.Services.AddControllers().AddApplicationPart(typeof(Gateway::ApiGateway.ApiAssembly).Assembly);
        gatewayBuilder.Services.Configure<Gateway::ApiGateway.Settings.BillingClientSettings>(settings =>
        {
            settings.TimeoutSeconds = 15;
        });
        gatewayBuilder.Services.AddSingleton(new Gateway::Backend.Contracts.Billing.PaymentGrpc.PaymentGrpcClient(channel));
        await using var gateway = gatewayBuilder.Build();
        gateway.MapControllers();
        await gateway.StartAsync();
        using var http = gateway.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", "test-cashier");
        http.DefaultRequestHeaders.Add("Idempotency-Key", fixture.Key);
        var path = $"/api/bills/{bill.BillId}/payments/cash";
        using var first = await http.PostAsJsonAsync(path, fixture.Body(300));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using var replay = await http.PostAsJsonAsync(path, fixture.Body(300));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("Paid", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        var work = Assert.Single(await fixture.Db.LoyaltySettlements.AsNoTracking().ToListAsync());
        Assert.Equal(bill.CustomerRef, work.CustomerId);
        Assert.Equal(bill.RestaurantId, work.RestaurantId);
        Assert.Equal(bill.TotalAmount, work.EligibleAmount);
    }
}

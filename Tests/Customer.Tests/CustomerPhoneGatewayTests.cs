extern alias Gateway;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Customer.API.GrpcServices;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Persistence.RestaurantIsolation;
using Xunit;

namespace Customer.Tests;

public sealed class CustomerPhoneGatewayTests
{
    [Fact]
    public async Task RestCreateAndLookupShareNineTenAndInternationalPhoneWithoutAwardingPoints()
    {
        using var fixture = new CustomerTestFixture();
        var backendBuilder = WebApplication.CreateBuilder();
        backendBuilder.WebHost.UseTestServer();
        backendBuilder.Services.AddGrpc();
        backendBuilder.Services.AddSingleton(new CustomerGrpcService(fixture.LoyaltyService, fixture.Db, new RestaurantDataScope()));
        await using var backend = backendBuilder.Build();
        backend.MapGrpcService<CustomerGrpcService>();
        await backend.StartAsync();
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = backend.GetTestServer().CreateHandler()
        });
        var gatewayBuilder = WebApplication.CreateBuilder();
        gatewayBuilder.WebHost.UseTestServer();
        gatewayBuilder.Services.AddControllers().AddApplicationPart(typeof(Gateway::ApiGateway.ApiAssembly).Assembly);
        gatewayBuilder.Services.AddSingleton(new Gateway::Backend.Contracts.Customer.CustomerGrpc.CustomerGrpcClient(channel));
        await using var gateway = gatewayBuilder.Build();
        gateway.MapControllers();
        await gateway.StartAsync();
        using var http = gateway.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", "test-staff");
        string? customerId = null;
        foreach (var phone in new[] { "912345678", "0912345678", "+84 912 345 678" })
        {
            using var created = await http.PostAsJsonAsync("/api/customers", new
            {
                PhoneNumber = phone
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var result = json.RootElement.GetProperty("result");
            customerId ??= result.GetProperty("customerId").GetString();
            Assert.Equal(customerId, result.GetProperty("customerId").GetString());
            Assert.Equal("0912345678", result.GetProperty("normalizedPhone").GetString());
            using var lookup = await http.GetAsync("/api/customers/by-phone/" + Uri.EscapeDataString(phone));
            Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
            using var profile = JsonDocument.Parse(await lookup.Content.ReadAsStringAsync());
            Assert.Equal(customerId, profile.RootElement.GetProperty("result").GetProperty("customerId").GetString());
        }

        using var invalid = await http.PostAsJsonAsync("/api/customers", new
        {
            PhoneNumber = "abc0912345678"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(1, await fixture.Db.Customers.CountAsync());
        Assert.Empty(await fixture.Db.LoyaltyEntries.ToListAsync());
    }
}

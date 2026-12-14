extern alias restaurantapi;
extern alias customerapi;

using System.Net;
using System.Net.Http.Json;
using ApiGateway.DTOs.Restaurant;
using Backend.Contracts.Restaurant;
using Customer.DAL.Models;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Restaurant.BLL.Interfaces;
using Restaurant.DAL.Models;
using RestaurantDbContext = Restaurant.DAL.Models.RestaurantDbContext;
using Shared.Persistence.RestaurantIsolation;
using Xunit;

namespace Restaurant.Tests;

public sealed partial class GatewayFlowTests
{
    [Fact]
    public async Task AnonymousPhoneJoinResolvesCustomerThroughRealRestaurantAndCustomerGrpcInSessionRestaurant()
    {
        var session = await CreateGuestSession();
        Guid restaurantId;
        using (var scope = _restaurant.Services.CreateScope())
        {
            restaurantId = await scope.ServiceProvider.GetRequiredService<IGuestAccessService>()
                .ResolveJoinScope(session.TableSessionId, "0912345678", default);
        }

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CustomerDbContext>().UseSqlite(connection).Options;
        var otherRestaurant = Guid.NewGuid();
        var foreignCustomer = Guid.NewGuid();
        foreach (var owner in new[] { restaurantId, otherRestaurant })
        {
            var selected = new RestaurantDataScope();
            selected.Select(owner);
            await using var db = new GuestCustomerDb(options, selected);
            await db.Database.EnsureCreatedAsync();
            var tier = Guid.NewGuid();
            db.LoyaltyTiers.Add(new LoyaltyTier
            {
                LoyaltyTierId = tier,
                LoyaltyTierCode = "BRONZE",
                LoyaltyTierName = "Đồng",
                RestaurantId = owner
            });
            db.LoyaltyPolicies.Add(new LoyaltyPolicy
            {
                PolicyId = Guid.NewGuid(),
                Version = 1,
                SpendPerPoint = 1000,
                MoneyPerRedeemedPoint = 100,
                EffectiveFrom = DateTime.UtcNow.AddDays(-1),
                RestaurantId = owner
            });
            if (owner == otherRestaurant)
            {
                db.Customers.Add(new global::Customer.DAL.Models.Customer
                {
                    CustomerId = foreignCustomer,
                    NormalizedPhone = "0912345678",
                    CustomerName = "Foreign restaurant member",
                    LoyaltyTierId = tier,
                    RestaurantId = owner
                });
            }

            await db.SaveChangesAsync();
        }

        WebApplicationFactory<restaurantapi::Restaurant.API.ApiAssembly>? linkedRestaurant = null;
        await using var customer = new WebApplicationFactory<customerapi::Customer.API.GrpcServices.CustomerGrpcService>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:DefaultConnection", "Server=unused;Database=unused");
            builder.UseSetting("GrpcServices:Restaurant", "http://restaurant.test");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<CustomerDbContext>();
                services.AddScoped<CustomerDbContext>(provider => new GuestCustomerDb(options,
                    provider.GetRequiredService<RestaurantDataScope>()));
                services.AddGrpcClient<customerapi::Backend.Contracts.Restaurant.GuestAccessGrpc.GuestAccessGrpcClient>()
                    .ConfigurePrimaryHttpMessageHandler(() => linkedRestaurant!.Server.CreateHandler());
            });
        });
        await using var realRestaurant = _restaurant.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IGuestLoyaltyCustomerClient>();
                services.AddScoped<IGuestLoyaltyCustomerClient, restaurantapi::Restaurant.API.Management.GuestLoyaltyCustomerClient>();
                services.AddGrpcClient<restaurantapi::Backend.Contracts.Customer.CustomerGrpc.CustomerGrpcClient>(settings =>
                {
                    settings.Address = new Uri("http://customer.test");
                }).ConfigurePrimaryHttpMessageHandler(() => customer.Server.CreateHandler());
            });
        });
        linkedRestaurant = realRestaurant;
        using var channel = GrpcChannel.ForAddress("http://restaurant.test", new GrpcChannelOptions
        {
            HttpHandler = realRestaurant.Server.CreateHandler()
        });
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(ApiGateway.ApiAssembly).Assembly);
        builder.Services.AddSingleton(new GuestAccessGrpc.GuestAccessGrpcClient(channel));
        await using var gateway = builder.Build();
        gateway.MapControllers();
        await gateway.StartAsync();
        using var http = gateway.GetTestClient();
        http.DefaultRequestHeaders.Add("x-restaurant-id", otherRestaurant.ToString());
        using var response = await http.PostAsJsonAsync($"/api/table-sessions/{session.TableSessionId}/guest-access/join", new
        {
            PhoneOrCode = "0912345678",
            RestaurantId = otherRestaurant,
            CustomerId = foreignCustomer
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await Read<GuestAccessDto>(response);
        Assert.NotNull(result.CustomerId);
        Assert.NotEqual(foreignCustomer, result.CustomerId);
        Assert.Equal("Linked", result.LoyaltyLinkStatus);
        var selectedScope = new RestaurantDataScope();
        selectedScope.Select(restaurantId);
        await using var verify = new GuestCustomerDb(options, selectedScope);
        var stored = await verify.Customers.SingleAsync();
        Assert.Equal(result.CustomerId, stored.CustomerId);
        Assert.Equal(restaurantId, stored.RestaurantId);
        Assert.Empty(await verify.LoyaltyEntries.ToListAsync());
        using (var scope = realRestaurant.Services.CreateScope())
        {
            Assert.Equal(stored.CustomerId, (await scope.ServiceProvider.GetRequiredService<RestaurantDbContext>()
                .TableSessions.AsNoTracking().SingleAsync()).LoyaltyCustomerRef);
        }

        using var customerChannel = GrpcChannel.ForAddress("http://customer.test", new GrpcChannelOptions
        {
            HttpHandler = customer.Server.CreateHandler()
        });
        var wire = new restaurantapi::Backend.Contracts.Customer.CustomerGrpc.CustomerGrpcClient(customerChannel);
        var denied = await Assert.ThrowsAsync<RpcException>(async () => await wire.GetOrCreateForGuestAsync(
            new restaurantapi::Backend.Contracts.Customer.GuestCustomerRequest
            {
                TableSessionId = session.TableSessionId.ToString(),
                Phone = "0912345678"
            }, new Metadata
            {
                { "x-restaurant-id", otherRestaurant.ToString() }
            }));
        Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
    }

    private sealed class GuestCustomerDb(DbContextOptions<CustomerDbContext> options, RestaurantDataScope selected)
        : CustomerDbContext(options, selected)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<global::Customer.DAL.Models.Customer>().Property(value => value.Version)
                .IsRowVersion().HasDefaultValue(new byte[8]);
        }
    }
}

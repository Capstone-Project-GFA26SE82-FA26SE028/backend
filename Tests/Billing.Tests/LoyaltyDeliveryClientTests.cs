using Backend.Contracts.Customer;
using Billing.API.Clients;
using Billing.API.Settings;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Billing.Tests;

public sealed class LoyaltyDeliveryClientTests
{
    [Fact]
    public async Task DurableDeliveryDoesNotSwallowAnUnavailableCustomerService()
    {
        var transport = new UnavailableCustomer();
        var client = new CustomerLoyaltyClient(transport, NullLogger<CustomerLoyaltyClient>.Instance,
            new HttpContextAccessor(), Options.Create(new RestaurantAccessSettings
            {
                TimeoutSeconds = 5
            }));
        var error = await Assert.ThrowsAsync<RpcException>(() => client.CompleteSettlementAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100000, default));
        Assert.Equal(StatusCode.Unavailable, error.StatusCode);
        Assert.Equal(1, transport.Calls);
    }

    private sealed class UnavailableCustomer : CustomerGrpc.CustomerGrpcClient
    {
        public int Calls { get; private set; }

        public override AsyncUnaryCall<EarnPointsReply> EarnPointsAsync(EarnPointsRequest request, CallOptions options)
        {
            Calls++;
            Assert.NotNull(options.Headers);
            Assert.Contains(options.Headers, value => value.Key == "x-restaurant-id");
            return new AsyncUnaryCall<EarnPointsReply>(Task.FromException<EarnPointsReply>(
                new RpcException(new Status(StatusCode.Unavailable, "Isolated outage"))),
                Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () =>
                {
                });
        }
    }
}

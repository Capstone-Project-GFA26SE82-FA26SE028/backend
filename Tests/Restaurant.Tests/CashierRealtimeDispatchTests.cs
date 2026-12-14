using ApiGateway.Controllers.Billing;
using ApiGateway.Realtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Shared.Common.Realtime;
using Xunit;

namespace Restaurant.Tests;

public sealed class CashierRealtimeDispatchTests
{
    [Fact]
    public async Task InternalDispatchRequiresServiceKeyAndPreservesAllRoutingFields()
    {
        var publisher = new Publisher();
        var config = Configuration();
        var controller = new InternalCashierRealtimeController(publisher, config)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        var payload = Event();
        var rejected = Assert.IsType<ObjectResult>(await controller.Publish([payload], default));
        Assert.Equal(403, rejected.StatusCode);
        Assert.Empty(publisher.Events);
        controller.Request.Headers["x-notification-key"] = config["Notifications:ServiceKey"];
        Assert.IsType<OkObjectResult>(await controller.Publish([payload], default));
        var sent = Assert.Single(publisher.Events);
        Assert.Equal(payload.EventId, sent.EventId);
        Assert.Equal(payload.RestaurantId, sent.RestaurantId);
        Assert.Equal(payload.TableSessionIds, sent.TableSessionIds);
        Assert.Equal(payload.JointBillId, sent.JointBillId);
        Assert.Equal(payload.BillId, sent.BillId);
        Assert.Equal(payload.Status, sent.Status);
        publisher.Fail = true;
        await Assert.ThrowsAsync<IOException>(() => controller.Publish([payload], default));
    }

    private static IConfiguration Configuration()
    {
        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:ServiceKey"] = new string('k', 40),
            ["Notifications:GatewayUrl"] = "http://gateway.test"
        }).Build();
    }

    private static CashierStateEvent Event()
    {
        return new CashierStateEvent
        {
            RestaurantId = Guid.NewGuid(),
            Scope = "joint-bills",
            Action = "joint_bill_paid",
            JointBillId = Guid.NewGuid(),
            BillId = Guid.NewGuid(),
            TableSessionIds = [Guid.NewGuid(), Guid.NewGuid()],
            Status = "Paid"
        };
    }

    private sealed class Publisher : IRestaurantStaffRealtimePublisher
    {
        public List<RestaurantStaffRealtimeEvent> Events { get; } = [];
        public bool Fail { get; set; }

        public Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public Task PublishCashierCommittedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            if (Fail)
            {
                throw new IOException("Gateway dispatch failed.");
            }

            Events.Add(payload);
            return Task.CompletedTask;
        }
    }

}

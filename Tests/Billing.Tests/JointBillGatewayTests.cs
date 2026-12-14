extern alias Gateway;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wire = Gateway::Backend.Contracts.Billing;

namespace Billing.Tests;

public sealed class JointBillGatewayTests
{
    [Fact]
    public async Task PreviewChangedReturns409WithFreshPreviewAndFailureEnvelope()
    {
        var restaurant = Guid.NewGuid();
        var key = Guid.NewGuid();
        await using var app = await Start(new BillingUnaryInvoker((method, body, options) =>
        {
            Assert.EndsWith("/Create", method);
            var request = Assert.IsType<Wire.JointBillCommand>(body);
            Assert.Equal(restaurant.ToString(), request.RestaurantId);
            Assert.Equal(key.ToString(), request.JointBillId);
            Assert.Equal("Bearer cashier", options.Headers!.GetValue("authorization"));
            return new Wire.JointBillPayload
            {
                Payload = "{\"httpStatus\":409,\"code\":\"PreviewChanged\",\"status\":\"PreviewChanged\",\"preview\":{\"bill\":{\"totalAmount\":123000}}}"
            };
        }));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "cashier");
        client.DefaultRequestHeaders.Add("Idempotency-Key", key.ToString());
        using var response = await client.PostAsJsonAsync($"/api/restaurants/{restaurant}/joint-bills", new
        {
            primarySessionId = Guid.NewGuid(),
            tableSessionIds = new[] { Guid.NewGuid() },
            cashShiftId = Guid.NewGuid(),
            previewToken = new string('a', 64)
        });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("isSuccess").GetBoolean());
        Assert.Equal("PreviewChanged", json.RootElement.GetProperty("result").GetProperty("code").GetString());
        Assert.Equal(123000, json.RootElement.GetProperty("result").GetProperty("preview")
            .GetProperty("bill").GetProperty("totalAmount").GetInt32());
    }

    [Fact]
    public async Task MissingAuthenticationAndMalformedKeyDoNotCallBilling()
    {
        await using var app = await Start(new BillingUnaryInvoker((_, _, _) => throw new InvalidOperationException()));
        using var client = app.GetTestClient();
        var path = $"/api/restaurants/{Guid.NewGuid()}/joint-bills/{Guid.NewGuid()}/cancel";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(path, null)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "cashier");
        client.DefaultRequestHeaders.Add("Idempotency-Key", "not-a-uuid");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(
            $"/api/restaurants/{Guid.NewGuid()}/joint-bills", new { })).StatusCode);
    }

    private static async Task<WebApplication> Start(CallInvoker invoker)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(Gateway::ApiGateway.ApiAssembly).Assembly);
        builder.Services.Configure<Gateway::ApiGateway.Settings.BillingClientSettings>(value => value.TimeoutSeconds = 30);
        builder.Services.AddSingleton(new Wire.JointBillGrpc.JointBillGrpcClient(invoker));
        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}

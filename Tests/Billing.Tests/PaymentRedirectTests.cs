extern alias Gateway;

using System.Net;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Billing.Tests;

public sealed class PaymentRedirectTests
{
    [Theory]
    [InlineData("https://api.dinelink.online/payment/cancel")]
    [InlineData("http://localhost:5173/payment/cancel")]
    [InlineData("http://untrusted.example/cancel")]
    [InlineData("https://user:password@ui.example/cancel")]
    [InlineData("https://ui.example/cancel#fragment")]
    public void BrokenSavedUrlsUseTheConfiguredFrontend(string saved)
    {
        Assert.Equal("https://dinelink.online/payment/cancel", PayOsRedirectUrls.Resolve(saved,
            "https://dinelink.online/payment/cancel", "https://api.dinelink.online"));
    }

    [Fact]
    public void ServerCannotFallbackToItsOwnApiOrigin()
    {
        Assert.Throws<BillingException>(() => PayOsRedirectUrls.Resolve(null,
            "https://api.dinelink.online/payment/cancel", "https://api.dinelink.online"));
        Assert.Equal("https://merchant.example/return", PayOsRedirectUrls.Resolve("https://merchant.example/return",
            "https://dinelink.online/payment/success", "https://api.dinelink.online"));
    }

    [Theory]
    [InlineData("cancel", "CANCELLED", "true")]
    [InlineData("success", "PAID", "false")]
    public async Task LegacyApiLinksRedirectThroughTheRealHttpEndpoint(string action, string status, string cancelled)
    {
        await using var app = Build("https://dinelink.online/payment/success?source=payos", "https://dinelink.online/payment/cancel?source=payos");
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync($"/payment/{action}?code=00&id=link-123&cancel={cancelled}&status={status}&orderCode=6499302612187635&redirect=https%3A%2F%2Fevil.example");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var target = response.Headers.Location!;
        Assert.Equal("dinelink.online", target.Host);
        Assert.Equal($"/payment/{action}", target.AbsolutePath);
        Assert.Contains("source=payos", target.Query);
        Assert.Contains("orderCode=6499302612187635", target.Query);
        Assert.Contains($"status={status}", target.Query);
        Assert.Contains($"cancel={cancelled}", target.Query);
        Assert.DoesNotContain("evil.example", target.AbsoluteUri);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    [Theory]
    [InlineData("https://localhost/payment/cancel")]
    [InlineData("https://api.old.example/payment/cancel")]
    [InlineData("https://user:password@dinelink.online/payment/cancel")]
    [InlineData("//evil.example/payment/cancel")]
    [InlineData("")]
    public async Task InvalidDestinationCannotCreateAnOpenRedirectOrLoop(string destination)
    {
        await using var app = Build(destination, destination);
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/payment/cancel");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task DuplicateProviderParametersAreRejected()
    {
        await using var app = Build("https://dinelink.online/payment/success", "https://dinelink.online/payment/cancel");
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/payment/cancel?status=PAID&status=CANCELLED");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static WebApplication Build(string success, string cancel)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(Gateway::ApiGateway.ApiAssembly).Assembly);
        builder.Services.Configure<Gateway::ApiGateway.Settings.PaymentRedirectSettings>(settings =>
        {
            settings.ReturnUrl = success;
            settings.CancelUrl = cancel;
        });
        var app = builder.Build();
        app.MapControllers();
        return app;
    }
}

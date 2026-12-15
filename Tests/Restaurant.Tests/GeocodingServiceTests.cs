using System.Net;
using System.Text;
using ApiGateway.Services;
using ApiGateway.Settings;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Restaurant.Tests;

public sealed class GeocodingServiceTests
{
    [Fact]
    public async Task VietMapAutocompletePlaceAndReverseReturnExactCoordinates()
    {
        var requests = new List<string>();
        var handler = new StubHandler(req =>
        {
            requests.Add(req.RequestUri!.ToString());
            if (req.RequestUri.AbsolutePath.EndsWith("/autocomplete/v4", StringComparison.Ordinal))
            {
                return Json("""
                [
                  {
                    "ref_id": "auto-vm-1",
                    "name": "197 Trần Phú",
                    "address": "Phường 4, Quận 5, Thành Phố Hồ Chí Minh",
                    "display": "197 Trần Phú, Phường 4, Quận 5, Thành Phố Hồ Chí Minh"
                  }
                ]
                """);
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/place/v4", StringComparison.Ordinal))
            {
                return Json("""
                {
                  "display": "197 Đường Trần Phú, Phường 4, Quận 5, Thành Phố Hồ Chí Minh",
                  "lat": 10.7592229,
                  "lng": 106.6759027
                }
                """);
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/reverse/v4", StringComparison.Ordinal))
            {
                return Json("""
                {
                  "display": "197 Đường Trần Phú, Phường 4, Quận 5, Thành Phố Hồ Chí Minh",
                  "lat": 10.7592229,
                  "lng": 106.6759027
                }
                """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var service = CreateService(handler, vietMapKey: "vm-test-key");
        var list = await service.SearchAsync("197 Trần Phú", 10.76, 106.67, default);
        var item = Assert.Single(list);
        Assert.Equal("auto-vm-1", item.PlaceId);
        Assert.Null(item.Latitude);
        Assert.Contains("focus=10.760000,106.670000", requests[0]);

        var detail = await service.GetPlaceDetailAsync(item.PlaceId!, default);
        Assert.NotNull(detail);
        Assert.Equal("10.759223", detail.Latitude);
        Assert.Equal("106.675903", detail.Longitude);

        var reversed = await service.ReverseGeocodeAsync(10.759223, 106.675903, default);
        Assert.Equal("197 Đường Trần Phú, Phường 4, Quận 5, Thành Phố Hồ Chí Minh", reversed);
    }

    [Fact]
    public async Task VietMapSearchResolvesPlaceDetailWhenCoordinatesOmitted()
    {
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/search/v4", StringComparison.Ordinal))
            {
                return Json("""
                [
                  {
                    "ref_id": "search-vm-1",
                    "display": "197 Đường Trần Phú, Phường 4, Quận 5, Thành Phố Hồ Chí Minh"
                  }
                ]
                """);
            }

            if (req.RequestUri.AbsolutePath.EndsWith("/place/v4", StringComparison.Ordinal))
            {
                return Json("""
                {
                  "display": "197 Đường Trần Phú, Phường 4, Quận 5, Thành Phố Hồ Chí Minh",
                  "lat": 10.7592229,
                  "lng": 106.6759027
                }
                """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var service = CreateService(handler, vietMapKey: "vm-test-key");
        var found = await service.GeocodeAsync("197 Trần Phú", null, null, default);

        Assert.NotNull(found);
        Assert.Equal("10.759223", found.Latitude);
        Assert.Equal("106.675903", found.Longitude);
    }

    [Fact]
    public async Task ReturnsEmptyWithoutCallingUpstreamWhenVietMapUnconfigured()
    {
        var called = false;
        var handler = new StubHandler(_ =>
        {
            called = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var service = CreateService(handler);
        Assert.Empty(await service.SearchAsync("197 Trần Phú", null, null, default));
        Assert.Null(await service.GeocodeAsync("197 Trần Phú", null, null, default));
        Assert.Null(await service.ReverseGeocodeAsync(10.759223, 106.675903, default));
        Assert.False(called);
    }

    private static GeocodingService CreateService(HttpMessageHandler handler, string vietMapKey = "")
    {
        var http = new HttpClient(handler);
        return new GeocodingService(
            http,
            new StaticOptions<VietMapSettings>(new VietMapSettings { ApiKey = vietMapKey }),
            new MemoryCache(new MemoryCacheOptions()),
            NullLogger<GeocodingService>.Instance);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private sealed class StaticOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

using System.Net;
using System.Net.Http.Json;
using ApiGateway.Controllers.Ordering;
using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Ordering;
using Backend.Contracts.Restaurant;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;
using Xunit;

namespace Restaurant.Tests;

public sealed class TableSessionCartRealtimeTests
{
    [Fact]
    public async Task GatewayExposesTableSessionHubNegotiateEndpointUnderApiPath()
    {
        await using var gateway = new WebApplicationFactory<ApiGateway.ApiAssembly>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Notifications:ServiceKey", "");
            builder.UseSetting("GrpcServices:Identity", "http://identity.test");
            builder.UseSetting("GrpcServices:Restaurant", "http://restaurant.test");
            builder.UseSetting("GrpcServices:Ordering", "http://ordering.test");
            builder.UseSetting("GrpcServices:Catalog", "http://catalog.test");
            builder.UseSetting("GrpcServices:Inventory", "http://inventory.test");
            builder.UseSetting("GrpcServices:Billing", "http://billing.test");
            builder.UseSetting("GrpcServices:AI", "http://ai.test");
        });

        using var client = gateway.CreateClient();
        using var response = await client.PostAsync("/api/hubs/table-session/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains("connectionId", json);
        Assert.Contains("availableTransports", json);
    }

    [Fact]
    public async Task JoinTableSessionRequiresGuestCookie()
    {
        var sessionId = Guid.NewGuid();
        var hub = CreateHub(new FakeGuestAccessClient(_ => throw new InvalidOperationException("Should not call gRPC")), null, out _);

        var exception = await Assert.ThrowsAsync<HubException>(() => hub.JoinTableSession(sessionId));
        Assert.Contains("quyền", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task JoinTableSessionRejectsWhenGuestAccessGrpcDenies()
    {
        var sessionId = Guid.NewGuid();
        var hub = CreateHub(
            new FakeGuestAccessClient(_ => throw new RpcException(new Status(StatusCode.Unauthenticated, "Phiên không hợp lệ."))),
            $"guest_access_{sessionId:N}=bad-token",
            out _);

        var exception = await Assert.ThrowsAsync<HubException>(() => hub.JoinTableSession(sessionId));
        Assert.Equal("Phiên không hợp lệ.", exception.Message);
    }

    [Fact]
    public async Task JoinTableSessionAddsConnectionToSessionGroupWhenCookieValid()
    {
        var sessionId = Guid.NewGuid();
        GuestAccessRequest? captured = null;
        var hub = CreateHub(
            new FakeGuestAccessClient(req =>
            {
                captured = req;
                return new GuestAccessReply
                {
                    TableSessionId = sessionId.ToString(),
                    ExpiresAt = DateTimeOffset.UtcNow.AddHours(1).ToString("O")
                };
            }),
            $"guest_access_{sessionId:N}=valid-guest-token",
            out var groups);

        await hub.JoinTableSession(sessionId);

        Assert.NotNull(captured);
        Assert.Equal(sessionId.ToString(), captured!.TableSessionId);
        Assert.Equal("valid-guest-token", captured.Token);
        Assert.Single(groups.Added);
        Assert.Equal(("conn-1", TableSessionHub.GroupName(sessionId)), groups.Added[0]);
    }

    [Fact]
    public async Task CartControllerPublishesRealtimeEventsOnUpdateAndDelete()
    {
        var sessionId = Guid.NewGuid();
        var cartId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var publisher = new RecordingPublisher();
        var controller = new CartController(
            new FakeCartGrpcClient(sessionId, cartId, itemId),
            publisher,
            Options.Create(new OrderingClientSettings { TimeoutSeconds = 10 }))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        var updateResult = await controller.Update(sessionId, cartId, new CartWriteDTO
        {
            Version = "v1",
            Items =
            [
                new SelectionDTO
                {
                    ItemId = itemId,
                    Quantity = 2
                }
            ]
        }, CancellationToken.None);

        var updateObject = Assert.IsType<ObjectResult>(updateResult);
        Assert.Equal(200, updateObject.StatusCode);
        Assert.Single(publisher.Events);
        var updatedEvent = publisher.Events[0];
        Assert.Equal("updated", updatedEvent.Action);
        Assert.Equal(sessionId, updatedEvent.TableSessionId);
        Assert.Equal(cartId, updatedEvent.CartId);
        Assert.Equal("v2", updatedEvent.Version);
        Assert.NotNull(updatedEvent.Cart);

        var deleteResult = await controller.Delete(sessionId, cartId, "v2", CancellationToken.None);
        var deleteObject = Assert.IsType<ObjectResult>(deleteResult);
        Assert.Equal(200, deleteObject.StatusCode);
        Assert.Equal(2, publisher.Events.Count);
        Assert.Equal("deleted", publisher.Events[1].Action);
        Assert.Equal(cartId, publisher.Events[1].CartId);
    }

    [Fact]
    public async Task OrderControllerPublishesOrderedEventWhenGuestCartSubmitted()
    {
        var sessionId = Guid.NewGuid();
        var cartId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var publisher = new RecordingPublisher();
        var controller = new OrderController(
            new FakeOrderGrpcClient(sessionId, orderId),
            publisher,
            Options.Create(new OrderingClientSettings { TimeoutSeconds = 10 }))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        var result = await controller.Create(sessionId, new CreateOrderDTO
        {
            CartId = cartId,
            CartVersion = "v2",
            Items = []
        }, "idem-1", CancellationToken.None);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(201, objectResult.StatusCode);
        Assert.Single(publisher.Events);
        Assert.Equal("ordered", publisher.Events[0].Action);
        Assert.Equal(sessionId, publisher.Events[0].TableSessionId);
        Assert.Equal(cartId, publisher.Events[0].CartId);
    }

    [Fact]
    public async Task CartRealtimePublisherSwallowsHubErrors()
    {
        var publisher = new CartRealtimePublisher(
            new ThrowingHubContext(),
            NullLogger<CartRealtimePublisher>.Instance);

        await publisher.PublishCartUpdatedAsync(new CartRealtimeEvent
        {
            TableSessionId = Guid.NewGuid(),
            Action = "updated"
        }, CancellationToken.None);
    }

    private static TableSessionHub CreateHub(
        GuestAccessGrpc.GuestAccessGrpcClient guestAccessClient,
        string? cookieHeader,
        out FakeGroupManager groups)
    {
        var httpContext = new DefaultHttpContext();
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            httpContext.Request.Headers.Cookie = cookieHeader;
        }

        httpContext.Features.Set<IHttpContextFeature>(new FakeHttpContextFeature(httpContext));
        groups = new FakeGroupManager();
        return new TableSessionHub(guestAccessClient)
        {
            Context = new FakeHubCallerContext(httpContext),
            Groups = groups
        };
    }

    private sealed class RecordingPublisher : ICartRealtimePublisher
    {
        public List<CartRealtimeEvent> Events { get; } = [];

        public Task PublishCartUpdatedAsync(CartRealtimeEvent payload, CancellationToken ct)
        {
            Events.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGuestAccessClient(Func<GuestAccessRequest, GuestAccessReply> handler)
        : GuestAccessGrpc.GuestAccessGrpcClient
    {
        public override AsyncUnaryCall<GuestAccessReply> GetMeAsync(
            GuestAccessRequest request,
            CallOptions options)
        {
            return new AsyncUnaryCall<GuestAccessReply>(
                Task.Run(() => handler(request)),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeCartGrpcClient(Guid sessionId, Guid cartId, Guid itemId)
        : CartGrpc.CartGrpcClient
    {
        public override AsyncUnaryCall<CartInfo> UpdateAsync(
            CartUpdateRequest request,
            CallOptions options)
        {
            var reply = new CartInfo
            {
                CartId = cartId.ToString(),
                TableSessionId = sessionId.ToString(),
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
                Version = "v2",
                Quote = new QuoteInfo
                {
                    IsValid = true,
                    Message = "OK",
                    EvaluatedAt = DateTimeOffset.UtcNow.ToString("O"),
                    TotalAmount = "100000"
                }
            };
            reply.Items.Add(new SelectionInfo
            {
                ItemId = itemId.ToString(),
                Quantity = 2
            });

            return new AsyncUnaryCall<CartInfo>(
                Task.FromResult(reply),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }

        public override AsyncUnaryCall<Empty> DeleteAsync(
            CartIdRequest request,
            CallOptions options)
        {
            return new AsyncUnaryCall<Empty>(
                Task.FromResult(new Empty()),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeOrderGrpcClient(Guid sessionId, Guid orderId)
        : OrderGrpc.OrderGrpcClient
    {
        public override AsyncUnaryCall<CreateOrderReply> CreateAsync(
            CreateOrderRequest request,
            CallOptions options)
        {
            var reply = new CreateOrderReply
            {
                Created = true,
                Result = new OrderInfo
                {
                    OrderId = orderId.ToString(),
                    OrderNumber = "ORD-001",
                    TableSessionId = sessionId.ToString(),
                    Source = "Guest",
                    Status = "PendingConfirmation",
                    Version = "v1",
                    CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
                    TotalAmount = "100000"
                }
            };

            return new AsyncUnaryCall<CreateOrderReply>(
                Task.FromResult(reply),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeHubCallerContext(HttpContext httpContext) : HubCallerContext
    {
        private readonly Dictionary<object, object?> _items = new()
        {
            ["HttpContext"] = httpContext
        };

        public override string ConnectionId => "conn-1";

        public override string? UserIdentifier => null;

        public override System.Security.Claims.ClaimsPrincipal? User => httpContext.User;

        public override IDictionary<object, object?> Items => _items;

        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features => httpContext.Features;

        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort()
        {
        }
    }

    private sealed class FakeHttpContextFeature(HttpContext httpContext) : IHttpContextFeature
    {
        public HttpContext? HttpContext
        {
            get => httpContext;
            set => throw new NotSupportedException();
        }
    }

    private sealed class FakeGroupManager : IGroupManager
    {
        public List<(string ConnectionId, string GroupName)> Added { get; } = [];

        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Added.Add((connectionId, groupName));
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingHubContext : IHubContext<TableSessionHub>
    {
        public IHubClients Clients => new ThrowingHubClients();

        public IGroupManager Groups => new FakeGroupManager();
    }

    private sealed class ThrowingHubClients : IHubClients
    {
        public IClientProxy All => throw new NotImplementedException();

        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();

        public IClientProxy Client(string connectionId) => throw new NotImplementedException();

        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotImplementedException();

        public IClientProxy Group(string groupName) => new ThrowingClientProxy();

        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();

        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotImplementedException();

        public IClientProxy User(string userId) => throw new NotImplementedException();

        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotImplementedException();
    }

    private sealed class ThrowingClientProxy : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Hub failure");
        }
    }
}

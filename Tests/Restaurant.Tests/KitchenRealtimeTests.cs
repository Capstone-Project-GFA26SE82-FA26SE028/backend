using System.Net;
using System.Security.Claims;
using ApiGateway.Controllers.CatalogController;
using ApiGateway.Controllers.Ordering;
using ApiGateway.DTOs.Catalog;
using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Catalog;
using Backend.Contracts.Identity;
using Backend.Contracts.Ordering;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Restaurant.Tests;

public sealed class KitchenRealtimeTests
{
    [Fact]
    public async Task GatewayExposesRestaurantStaffHubNegotiateEndpointUnderApiPath()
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
        using var response = await client.PostAsync("/api/hubs/restaurant-staff/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains("connectionId", json);
        Assert.Contains("availableTransports", json);
    }

    [Fact]
    public async Task RestaurantStaffHubAbortsWhenRestaurantMissingAndJoinsGroupWhenValid()
    {
        var restaurantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var noRestaurantHub = CreateHub(
            new FakeUserGrpcClient(new UserReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Result = new UserInfo
                {
                    UserId = userId.ToString(),
                    IsActive = true,
                    RestaurantId = ""
                }
            }),
            "Bearer token-1",
            out var abortedContext,
            out _);

        await noRestaurantHub.OnConnectedAsync();
        Assert.True(abortedContext.Aborted);

        var validHub = CreateHub(
            new FakeUserGrpcClient(new UserReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Result = new UserInfo
                {
                    UserId = userId.ToString(),
                    IsActive = true,
                    RestaurantId = restaurantId.ToString()
                }
            }),
            "Bearer token-2",
            out var validContext,
            out var groups);

        await validHub.OnConnectedAsync();
        Assert.False(validContext.Aborted);
        Assert.Single(groups.Added);
        Assert.Equal(("conn-1", RestaurantStaffHub.RestaurantGroup(restaurantId)), groups.Added[0]);
    }

    [Fact]
    public async Task KitchenTaskControllerAndItemControllerPublishKitchenUpdatedEvents()
    {
        var restaurantId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        var kitchenPublisher = new RecordingKitchenPublisher();
        var sessionPublisher = new NoopSessionPublisher();
        var scopeResolver = new StaticScopeResolver(restaurantId);

        var kitchenController = new KitchenTaskController(
            new FakeKitchenTaskGrpcClient(sessionId, orderId, taskId, itemId),
            new FakeTableGrpcClient(),
            sessionPublisher,
            kitchenPublisher,
            scopeResolver,
            Options.Create(new OrderingClientSettings { TimeoutSeconds = 10 }))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        await kitchenController.SetStatus(taskId, new KitchenTaskStatusDTO { Status = "Cooking", Version = "v1" }, CancellationToken.None);
        await kitchenController.StartBatch(new KitchenBatchActionDTO { TaskIds = [taskId] }, CancellationToken.None);
        await kitchenController.CompleteBatch(new KitchenBatchActionDTO { TaskIds = [taskId] }, CancellationToken.None);

        Assert.Equal(3, kitchenPublisher.Events.Count);
        Assert.Equal("task_status", kitchenPublisher.Events[0].Action);
        Assert.Equal("batch_started", kitchenPublisher.Events[1].Action);
        Assert.Equal("batch_completed", kitchenPublisher.Events[2].Action);

        var itemController = new ItemController(
            new FakeItemGrpcClient(itemId),
            kitchenPublisher,
            scopeResolver,
            Options.Create(new CatalogClientSettings { TimeoutSeconds = 10 }))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        await itemController.SetStatus(itemId, new SetItemStatusDTO { Availability = "OutOfStock", Version = "v1" }, CancellationToken.None);

        Assert.Equal(4, kitchenPublisher.Events.Count);
        Assert.Equal("item_availability", kitchenPublisher.Events[3].Action);
        Assert.Equal(restaurantId, kitchenPublisher.Events[3].RestaurantId);
    }

    [Fact]
    public async Task RestaurantStaffScopeResolverUsesHeaderBeforeIdentityLookup()
    {
        var headerRestaurant = Guid.NewGuid();
        var identityRestaurant = Guid.NewGuid();
        var resolver = new RestaurantStaffScopeResolver(
            new FakeUserGrpcClient(new UserReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Result = new UserInfo
                {
                    UserId = Guid.NewGuid().ToString(),
                    IsActive = true,
                    RestaurantId = identityRestaurant.ToString()
                }
            }),
            NullLogger<RestaurantStaffScopeResolver>.Instance);

        var contextWithHeader = new DefaultHttpContext();
        contextWithHeader.Request.Headers["x-restaurant-id"] = headerRestaurant.ToString();
        Assert.Equal(headerRestaurant, await resolver.ResolveRestaurantIdAsync(contextWithHeader, CancellationToken.None));

        var contextWithBearer = new DefaultHttpContext();
        contextWithBearer.Request.Headers.Authorization = "Bearer valid-token";
        Assert.Equal(identityRestaurant, await resolver.ResolveRestaurantIdAsync(contextWithBearer, CancellationToken.None));
    }

    private static RestaurantStaffHub CreateHub(
        UserGrpc.UserGrpcClient usersClient,
        string? authorizationHeader,
        out FakeHubCallerContext callerContext,
        out FakeGroupManager groups)
    {
        var httpContext = new DefaultHttpContext();
        if (!string.IsNullOrEmpty(authorizationHeader))
        {
            httpContext.Request.Headers.Authorization = authorizationHeader;
        }

        httpContext.Features.Set<IHttpContextFeature>(new FakeHttpContextFeature(httpContext));
        callerContext = new FakeHubCallerContext(httpContext);
        groups = new FakeGroupManager();

        return new RestaurantStaffHub(usersClient, NullLogger<RestaurantStaffHub>.Instance)
        {
            Context = callerContext,
            Groups = groups
        };
    }

    private sealed class RecordingKitchenPublisher : IKitchenRealtimePublisher
    {
        public List<KitchenRealtimeEvent> Events { get; } = [];

        public Task PublishKitchenUpdatedAsync(KitchenRealtimeEvent payload, CancellationToken ct)
        {
            Events.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticScopeResolver(Guid restaurantId) : IRestaurantStaffScopeResolver
    {
        public Task<Guid?> ResolveRestaurantIdAsync(HttpContext? httpContext, CancellationToken ct)
        {
            return Task.FromResult<Guid?>(restaurantId);
        }
    }

    private sealed class NoopSessionPublisher : ITableSessionRealtimePublisher
    {
        public Task PublishOrdersUpdatedAsync(TableSessionOrdersRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;

        public Task PublishStaffCallUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;

        public Task PublishPaymentRequestUpdatedAsync(TableSessionServiceRequestRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;

        public Task PublishBillingUpdatedAsync(TableSessionBillingRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeUserGrpcClient(UserReply reply) : UserGrpc.UserGrpcClient
    {
        public override AsyncUnaryCall<UserReply> GetMeAsync(GetMeRequest request, CallOptions options)
        {
            return new AsyncUnaryCall<UserReply>(
                Task.FromResult(reply),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeTableGrpcClient : TableGrpc.TableGrpcClient;

    private sealed class FakeKitchenTaskGrpcClient(Guid sessionId, Guid orderId, Guid taskId, Guid itemId)
        : KitchenTaskGrpc.KitchenTaskGrpcClient
    {
        public override AsyncUnaryCall<KitchenTaskInfo> SetStatusAsync(KitchenTaskStatusRequest request, CallOptions options)
        {
            var info = new KitchenTaskInfo
            {
                KitchenTaskId = taskId.ToString(),
                KitchenStationId = Guid.NewGuid().ToString(),
                KitchenStationCode = "HOT",
                KitchenStationName = "Hot",
                OrderItemId = Guid.NewGuid().ToString(),
                OrderId = orderId.ToString(),
                OrderNumber = "ORD-1",
                TableSessionId = sessionId.ToString(),
                ItemId = itemId.ToString(),
                NameSnapshot = "Pho",
                Quantity = 1,
                Status = request.Status,
                QueuedAt = DateTimeOffset.UtcNow.ToString("O"),
                Version = "v2",
                Channel = "DineIn"
            };
            return Wrap(info);
        }

        public override AsyncUnaryCall<KitchenBatchActionReply> StartBatchAsync(KitchenBatchActionRequest request, CallOptions options)
        {
            return Wrap(new KitchenBatchActionReply { AffectedCount = 1, Status = "Cooking" });
        }

        public override AsyncUnaryCall<KitchenBatchActionReply> CompleteBatchAsync(KitchenBatchActionRequest request, CallOptions options)
        {
            return Wrap(new KitchenBatchActionReply { AffectedCount = 1, Status = "Ready" });
        }

        private static AsyncUnaryCall<T> Wrap<T>(T value)
        {
            return new AsyncUnaryCall<T>(
                Task.FromResult(value),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeItemGrpcClient(Guid itemId) : ItemGrpc.ItemGrpcClient
    {
        public override AsyncUnaryCall<ItemReply> SetStatusAsync(SetItemStatusRequest request, CallOptions options)
        {
            var reply = new ItemReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Message = "OK",
                Result = new ItemInfo
                {
                    ItemId = itemId.ToString(),
                    CategoryId = Guid.NewGuid().ToString(),
                    CategoryName = "Main",
                    ItemCode = "ITM-1",
                    ItemName = "Pho",
                    Availability = request.Availability,
                    Version = "v2"
                }
            };

            return new AsyncUnaryCall<ItemReply>(
                Task.FromResult(reply),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        }
    }

    private sealed class FakeHubCallerContext(HttpContext httpContext) : HubCallerContext
    {
        private readonly Dictionary<object, object?> _items = new();

        public bool Aborted { get; private set; }

        public override string ConnectionId => "conn-1";

        public override string? UserIdentifier => null;

        public override ClaimsPrincipal? User => httpContext.User;

        public override IDictionary<object, object?> Items => _items;

        public override IFeatureCollection Features => httpContext.Features;

        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort()
        {
            Aborted = true;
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
}

extern alias identityapi;

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using ApiGateway.Controllers.Notifications;
using ApiGateway.Realtime;
using Backend.Contracts.Identity;
using Grpc.Core;
using Identity.BLL.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using GatewayDispatcher = identityapi::Identity.API.Clients.GatewayNotificationRealtimeDispatcher;

namespace Restaurant.Tests;

public sealed class NotificationRealtimeTests
{
    private const string ValidKey = "50d87dc2f5083002ee45abdc1167c83eaec09252f103b327b8ac2d1fbf29478b";

    [Fact]
    public async Task GatewayExposesNotificationHubNegotiateEndpointUnderApiPath()
    {
        await using var gateway = new WebApplicationFactory<ApiGateway.ApiAssembly>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Notifications:ServiceKey", ValidKey);
            builder.UseSetting("GrpcServices:Identity", "http://identity.test");
            builder.UseSetting("GrpcServices:Restaurant", "http://restaurant.test");
            builder.UseSetting("GrpcServices:Ordering", "http://ordering.test");
            builder.UseSetting("GrpcServices:Catalog", "http://catalog.test");
            builder.UseSetting("GrpcServices:Inventory", "http://inventory.test");
            builder.UseSetting("GrpcServices:Billing", "http://billing.test");
            builder.UseSetting("GrpcServices:AI", "http://ai.test");
        });

        using var client = gateway.CreateClient();
        using var response = await client.PostAsync("/api/hubs/notifications/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains("connectionId", json);
        Assert.Contains("availableTransports", json);
    }

    [Fact]
    public async Task InternalNotificationControllerRequiresValidServiceKey()
    {
        var publisher = new RecordingNotificationPublisher();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Notifications:ServiceKey"] = ValidKey
            })
            .Build();

        var controller = new InternalNotificationController(publisher, config)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        var payload = new NotificationDispatchRequest
        {
            NotificationId = Guid.NewGuid(),
            RestaurantId = Guid.NewGuid(),
            Type = "Announcement",
            Title = "Test",
            RecipientUserIds = [Guid.NewGuid()]
        };

        var forbidden = await controller.Dispatch(payload, CancellationToken.None);
        Assert.Equal(403, Assert.IsType<ObjectResult>(forbidden).StatusCode);
        Assert.Empty(publisher.Dispatches);

        controller.HttpContext.Request.Headers["x-notification-key"] = ValidKey;
        var ok = await controller.Dispatch(payload, CancellationToken.None);
        Assert.IsType<OkObjectResult>(ok);
        Assert.Single(publisher.Dispatches);
    }

    [Fact]
    public async Task NotificationHubAbortsMissingTokenAndJoinsUserGroupWhenValid()
    {
        var userId = Guid.NewGuid();

        var missingHub = CreateHub(
            new FakeUserGrpcClient(_ => throw new InvalidOperationException("Should not call GetMe")),
            null,
            null,
            out var missingContext,
            out _);

        await missingHub.OnConnectedAsync();
        Assert.True(missingContext.Aborted);

        var validHub = CreateHub(
            new FakeUserGrpcClient(_ => new UserReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Result = new UserInfo
                {
                    UserId = userId.ToString(),
                    IsActive = true
                }
            }),
            null,
            "jwt-token-value",
            out var validContext,
            out var groups);

        await validHub.OnConnectedAsync();
        Assert.False(validContext.Aborted);
        Assert.Single(groups.Added);
        Assert.Equal(("conn-1", NotificationHub.UserGroup(userId)), groups.Added[0]);
    }

    [Fact]
    public async Task NotificationRealtimePublisherSendsToDistinctUserGroups()
    {
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var hubContext = new RecordingHubContext();
        var publisher = new NotificationRealtimePublisher(hubContext, NullLogger<NotificationRealtimePublisher>.Instance);

        await publisher.DispatchAsync(new NotificationDispatchRequest
        {
            NotificationId = Guid.NewGuid(),
            RestaurantId = Guid.NewGuid(),
            Type = "KitchenOrderAccepted",
            Title = "Mon moi",
            Message = "Co mon moi",
            EntityType = "Order",
            EntityId = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
            RecipientUserIds = [userA, userA, Guid.Empty, userB]
        }, CancellationToken.None);

        Assert.Single(hubContext.Sent);
        var sent = hubContext.Sent[0];
        Assert.Equal("NotificationReceived", sent.Method);
        Assert.Equal(2, sent.GroupNames.Count);
        Assert.Contains(NotificationHub.UserGroup(userA), sent.GroupNames);
        Assert.Contains(NotificationHub.UserGroup(userB), sent.GroupNames);
    }

    [Fact]
    public async Task GatewayNotificationRealtimeDispatcherPostsAndSwallowsErrors()
    {
        var capturedHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Uri? capturedUri = null;

        var handler = new StubHttpHandler(request =>
        {
            capturedUri = request.RequestUri;
            if (request.Headers.TryGetValues("x-notification-key", out var values))
            {
                capturedHeaders["x-notification-key"] = values.First();
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Notifications:GatewayUrl"] = "http://gateway.local:5000/",
                ["Notifications:ServiceKey"] = ValidKey
            })
            .Build();

        var dispatcher = new GatewayDispatcher(
            new HttpClient(handler),
            config,
            NullLogger<GatewayDispatcher>.Instance);

        await dispatcher.DispatchAsync(new NotificationRealtimeDispatch(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Announcement",
            "Title",
            "Body",
            "Announcement",
            Guid.NewGuid(),
            DateTime.UtcNow,
            [Guid.NewGuid()]), CancellationToken.None);

        Assert.Equal("http://gateway.local:5000/api/internal/notifications/dispatch", capturedUri?.ToString());
        Assert.Equal(ValidKey, capturedHeaders["x-notification-key"]);

        var throwingDispatcher = new GatewayDispatcher(
            new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("offline"))),
            config,
            NullLogger<GatewayDispatcher>.Instance);

        await throwingDispatcher.DispatchAsync(new NotificationRealtimeDispatch(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Announcement",
            "Title",
            "Body",
            "Announcement",
            Guid.NewGuid(),
            DateTime.UtcNow,
            [Guid.NewGuid()]), CancellationToken.None);
    }

    private static NotificationHub CreateHub(
        UserGrpc.UserGrpcClient usersClient,
        string? authorizationHeader,
        string? queryAccessToken,
        out FakeHubCallerContext callerContext,
        out FakeGroupManager groups)
    {
        var httpContext = new DefaultHttpContext();
        if (!string.IsNullOrEmpty(authorizationHeader))
        {
            httpContext.Request.Headers.Authorization = authorizationHeader;
        }

        if (!string.IsNullOrEmpty(queryAccessToken))
        {
            httpContext.Request.QueryString = new QueryString($"?access_token={queryAccessToken}");
        }

        httpContext.Features.Set<IHttpContextFeature>(new FakeHttpContextFeature(httpContext));
        callerContext = new FakeHubCallerContext(httpContext);
        groups = new FakeGroupManager();

        return new NotificationHub(usersClient, NullLogger<NotificationHub>.Instance)
        {
            Context = callerContext,
            Groups = groups
        };
    }

    private sealed class RecordingNotificationPublisher : INotificationRealtimePublisher
    {
        public List<NotificationDispatchRequest> Dispatches { get; } = [];

        public Task DispatchAsync(NotificationDispatchRequest payload, CancellationToken ct)
        {
            Dispatches.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUserGrpcClient(Func<Metadata?, UserReply> handler) : UserGrpc.UserGrpcClient
    {
        public override AsyncUnaryCall<UserReply> GetMeAsync(GetMeRequest request, CallOptions options)
        {
            return new AsyncUnaryCall<UserReply>(
                Task.Run(() => handler(options.Headers)),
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

    private sealed class RecordingHubContext : IHubContext<NotificationHub>
    {
        private readonly RecordingHubClients _clients = new();

        public List<(IReadOnlyList<string> GroupNames, string Method, object?[] Args)> Sent => _clients.Sent;

        public IHubClients Clients => _clients;

        public IGroupManager Groups => new FakeGroupManager();
    }

    private sealed class RecordingHubClients : IHubClients
    {
        public List<(IReadOnlyList<string> GroupNames, string Method, object?[] Args)> Sent { get; } = [];

        public IClientProxy All => throw new NotImplementedException();

        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();

        public IClientProxy Client(string connectionId) => throw new NotImplementedException();

        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotImplementedException();

        public IClientProxy Group(string groupName) => Groups([groupName]);

        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();

        public IClientProxy Groups(IReadOnlyList<string> groupNames) => new RecordingClientProxy(groupNames, Sent);

        public IClientProxy User(string userId) => throw new NotImplementedException();

        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotImplementedException();
    }

    private sealed class RecordingClientProxy(
        IReadOnlyList<string> groupNames,
        List<(IReadOnlyList<string> GroupNames, string Method, object?[] Args)> sent) : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            sent.Add((groupNames, method, args));
            return Task.CompletedTask;
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(handler(request));
        }
    }
}

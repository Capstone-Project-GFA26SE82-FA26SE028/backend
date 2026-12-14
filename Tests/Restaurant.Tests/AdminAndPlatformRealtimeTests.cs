using System.Security.Claims;
using ApiGateway.Controllers.Billing;
using ApiGateway.Controllers.IdentityController;
using ApiGateway.Controllers.RestaurantManagement;
using ApiGateway.DTOs.Billing;
using ApiGateway.DTOs.Identity;
using ApiGateway.DTOs.Restaurant;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Billing;
using Backend.Contracts.Identity;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Restaurant.Tests;

public sealed class AdminAndPlatformRealtimeTests
{
    [Fact]
    public async Task PlatformRealtimePublisherBroadcastsToPlatformAdminGroup()
    {
        var userId = Guid.NewGuid();
        var hub = new RecordingHubContext<NotificationHub>();
        var publisher = new PlatformRealtimePublisher(hub, NullLogger<PlatformRealtimePublisher>.Instance);

        await publisher.PublishPlatformUpdatedAsync(new PlatformRealtimeEvent
        {
            Scope = "sessions",
            Action = "session_created",
            UserId = userId
        }, CancellationToken.None);

        Assert.Single(hub.Sent);
        Assert.Equal(NotificationHub.PlatformAdminGroup, hub.Sent[0].Group);
        Assert.Equal("PlatformUpdated", hub.Sent[0].Method);
        var payload = Assert.IsType<PlatformRealtimeEvent>(hub.Sent[0].Arg);
        Assert.Equal("sessions", payload.Scope);
        Assert.Equal("session_created", payload.Action);
        Assert.Equal(userId, payload.UserId);
    }

    [Fact]
    public async Task NotificationHubAddsOnlyPlatformAdminUsersToPlatformAdminGroup()
    {
        var platformAdminId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        var adminHub = CreateNotificationHub(platformAdminId, "platform_admin", out var adminGroups);
        await adminHub.OnConnectedAsync();

        Assert.Equal(2, adminGroups.Added.Count);
        Assert.Contains(("conn-1", NotificationHub.UserGroup(platformAdminId)), adminGroups.Added);
        Assert.Contains(("conn-1", NotificationHub.PlatformAdminGroup), adminGroups.Added);

        var customerHub = CreateNotificationHub(customerId, "customer", out var customerGroups);
        await customerHub.OnConnectedAsync();

        Assert.Single(customerGroups.Added);
        Assert.Equal(("conn-1", NotificationHub.UserGroup(customerId)), customerGroups.Added[0]);
    }

    [Fact]
    public async Task TaxFeeAndPayOsControllersPublishSettingsUpdatedEvents()
    {
        var restaurantId = Guid.NewGuid();
        var staffPublisher = new RecordingStaffPublisher();
        var resolver = new StaticScopeResolver(restaurantId);
        var billingSettings = Options.Create(new BillingClientSettings { TimeoutSeconds = 10 });
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Authorization = "Bearer valid-token";
        var context = new ControllerContext { HttpContext = httpContext };

        var taxFeeController = new TaxFeePolicyController(
            new FakeTaxFeeClient(), billingSettings, staffPublisher, resolver)
        {
            ControllerContext = context
        };
        await taxFeeController.Create(new CreateTaxFeePolicyDTO
        {
            VatRate = 0.08m,
            ServiceRate = 0.05m,
            ServiceEnabled = true
        }, CancellationToken.None);

        var payOsController = new PaymentProviderConfigController(
            new FakePayOsClient(restaurantId), billingSettings, staffPublisher)
        {
            ControllerContext = context
        };
        await payOsController.Update(restaurantId, new SavePayOsConfigurationDTO
        {
            ClientId = "cid",
            ApiKey = "key",
            ChecksumKey = "sum",
            Enabled = true
        }, CancellationToken.None);

        Assert.Equal(2, staffPublisher.CashierEvents.Count);
        Assert.Equal("tax-fees", staffPublisher.CashierEvents[0].Scope);
        Assert.Equal("tax_fee_created", staffPublisher.CashierEvents[0].Action);
        Assert.Equal(restaurantId, staffPublisher.CashierEvents[0].RestaurantId);
        Assert.Equal("payment-settings", staffPublisher.CashierEvents[1].Scope);
        Assert.Equal("payos_updated", staffPublisher.CashierEvents[1].Action);
        Assert.Equal(restaurantId, staffPublisher.CashierEvents[1].RestaurantId);
    }

    [Fact]
    public async Task AuthAndSessionControllersPublishPlatformSessionEvents()
    {
        var userId = Guid.NewGuid();
        var platformPublisher = new RecordingPlatformPublisher();
        var context = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var authController = new AuthController(new FakeIdentityClient(userId), platformPublisher)
        {
            ControllerContext = context
        };
        await authController.Login(new LoginDTO { Email = "a@b.c", Password = "pw" }, CancellationToken.None);
        await authController.Logout(CancellationToken.None);

        var sessionController = new SessionController(new FakeSessionClient(), platformPublisher)
        {
            ControllerContext = context
        };
        await sessionController.Delete(Guid.NewGuid(), CancellationToken.None);
        await sessionController.DeleteAll(CancellationToken.None);

        Assert.Equal(4, platformPublisher.Events.Count);
        Assert.All(platformPublisher.Events, e => Assert.Equal("sessions", e.Scope));
        Assert.Equal(
            ["session_created", "session_revoked", "session_revoked", "sessions_revoked"],
            platformPublisher.Events.Select(e => e.Action).ToArray());
        Assert.Equal(userId, platformPublisher.Events[0].UserId);
    }

    [Fact]
    public async Task RegistrationAndRestaurantControllersPublishPlatformUpdatedEvents()
    {
        var registrationId = Guid.NewGuid();
        var restaurantId = Guid.NewGuid();
        var platformPublisher = new RecordingPlatformPublisher();
        var context = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var registrationController = new RestaurantRegistrationController(
            new FakeRegistrationClient(registrationId, restaurantId), platformPublisher)
        {
            ControllerContext = context
        };
        await registrationController.Create(new RestaurantRegistrationForm
        {
            RegistrationId = registrationId,
            Email = "owner@test.local",
            Password = "Password1!",
            FullName = "Owner",
            PhoneNumber = "0901234567",
            RestaurantName = "Nha hang test",
            Address = "123 Le Loi",
            Hotline = "0901234567",
            OpeningHours = [new OpeningHourDto { DayOfWeek = 1, OpenAt = "08:00", CloseAt = "22:00" }],
            BusinessCertificateImage = FakePng("biz.png"),
            FoodSafetyCertificateImage = FakePng("food.png"),
            LogoImage = FakePng("logo.png")
        }, CancellationToken.None);
        await registrationController.Approve(registrationId, CancellationToken.None);

        var restaurantController = new RestaurantController(
            new FakeRestaurantClient(restaurantId), platformPublisher)
        {
            ControllerContext = context
        };
        var body = new RestaurantWriteDto
        {
            RestaurantName = "Nha hang A",
            Address = "Dia chi A",
            Hotline = "0901234567",
            OpeningHours = [new OpeningHourDto { DayOfWeek = 1, OpenAt = "08:00", CloseAt = "22:00" }]
        };
        await restaurantController.Create(body, CancellationToken.None);
        await restaurantController.Update(restaurantId, body, CancellationToken.None);

        var logoController = new RestaurantLogoController(
            new FakeRestaurantClient(restaurantId), platformPublisher)
        {
            ControllerContext = context
        };
        await logoController.Upload(restaurantId, FakePng("new.png"), CancellationToken.None);

        Assert.Equal(5, platformPublisher.Events.Count);
        Assert.Equal(
            ["registrations", "registrations", "restaurants", "restaurants", "restaurants"],
            platformPublisher.Events.Select(e => e.Scope).ToArray());
        Assert.Equal(
            [
                "registration_submitted",
                "registration_approved",
                "restaurant_created",
                "restaurant_updated",
                "restaurant_logo_updated"
            ],
            platformPublisher.Events.Select(e => e.Action).ToArray());
        Assert.Equal(restaurantId, platformPublisher.Events[1].RestaurantId);
        Assert.Equal(restaurantId, platformPublisher.Events[4].RestaurantId);
    }

    private static IFormFile FakePng(string fileName)
    {
        var bytes = new byte[] { 137, 80, 78, 71 };
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", fileName);
    }

    private static NotificationHub CreateNotificationHub(Guid userId, string roleId, out FakeGroupManager groups)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Authorization = "Bearer valid-token";
        httpContext.Features.Set<IHttpContextFeature>(new FakeHttpContextFeature(httpContext));
        groups = new FakeGroupManager();

        return new NotificationHub(new FakeUserGrpcClient(userId, roleId), NullLogger<NotificationHub>.Instance)
        {
            Context = new FakeHubCallerContext(httpContext),
            Groups = groups
        };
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

    private sealed class RecordingStaffPublisher : IRestaurantStaffRealtimePublisher
    {
        public List<RestaurantStaffRealtimeEvent> CashierEvents { get; } = [];

        public Task PublishWaiterUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;

        public Task PublishCashierUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct)
        {
            CashierEvents.Add(payload);
            return Task.CompletedTask;
        }

        public Task PublishInventoryUpdatedAsync(RestaurantStaffRealtimeEvent payload, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingPlatformPublisher : IPlatformRealtimePublisher
    {
        public List<PlatformRealtimeEvent> Events { get; } = [];

        public Task PublishPlatformUpdatedAsync(PlatformRealtimeEvent payload, CancellationToken ct)
        {
            Events.Add(payload);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticScopeResolver(Guid restaurantId) : IRestaurantStaffScopeResolver
    {
        public Task<Guid?> ResolveRestaurantIdAsync(HttpContext? httpContext, CancellationToken ct)
            => Task.FromResult<Guid?>(restaurantId);
    }

    private sealed class FakeUserGrpcClient(Guid userId, string roleId) : UserGrpc.UserGrpcClient
    {
        public override AsyncUnaryCall<UserReply> GetMeAsync(GetMeRequest request, CallOptions options)
        {
            return Wrap(new UserReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Result = new UserInfo
                {
                    UserId = userId.ToString(),
                    RoleId = roleId,
                    IsActive = true
                }
            });
        }
    }

    private sealed class FakeTaxFeeClient : TaxFeePolicyGrpc.TaxFeePolicyGrpcClient
    {
        public override AsyncUnaryCall<TaxFeePolicyInfo> CreateAsync(CreateTaxFeePolicyRequest request, CallOptions options)
        {
            return Wrap(new TaxFeePolicyInfo
            {
                TaxFeePolicyId = Guid.NewGuid().ToString(),
                Version = 1,
                VatRate = "0.08",
                ServiceRate = "0.05",
                ServiceEnabled = true,
                EffectiveFrom = "2026-01-01T00:00:00+00:00"
            });
        }
    }

    private sealed class FakePayOsClient(Guid restaurantId) : PaymentProviderConfigGrpc.PaymentProviderConfigGrpcClient
    {
        public override AsyncUnaryCall<PayOsConfigurationInfo> UpdateAsync(SavePayOsConfigurationRequest request, CallOptions options)
        {
            return Wrap(new PayOsConfigurationInfo
            {
                RestaurantId = restaurantId.ToString(),
                Configured = true,
                ClientId = request.ClientId,
                Enabled = request.Enabled
            });
        }
    }

    private sealed class FakeIdentityClient(Guid userId) : IdentityGrpc.IdentityGrpcClient
    {
        public override AsyncUnaryCall<LoginReply> LoginAsync(LoginRequest request, CallOptions options)
        {
            return Wrap(new LoginReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Message = "OK",
                Result = new LoginResult
                {
                    User = new UserInfo
                    {
                        UserId = userId.ToString(),
                        RoleId = "waiter",
                        UserName = "w1",
                        Email = "a@b.c",
                        IsActive = true
                    },
                    AccessToken = "tok",
                    RefreshToken = "ref",
                    SessionId = Guid.NewGuid().ToString()
                }
            });
        }

        public override AsyncUnaryCall<LogoutReply> LogoutAsync(LogoutRequest request, CallOptions options)
        {
            return Wrap(new LogoutReply { IsSuccess = true, StatusCode = 200, Message = "OK" });
        }
    }

    private sealed class FakeSessionClient : SessionGrpc.SessionGrpcClient
    {
        public override AsyncUnaryCall<LogoutReply> DeleteAsync(DeleteSessionRequest request, CallOptions options)
            => Wrap(new LogoutReply { IsSuccess = true, StatusCode = 200, Message = "OK" });

        public override AsyncUnaryCall<LogoutReply> DeleteAllAsync(LogoutRequest request, CallOptions options)
            => Wrap(new LogoutReply { IsSuccess = true, StatusCode = 200, Message = "OK" });
    }

    private sealed class FakeRegistrationClient(Guid registrationId, Guid restaurantId)
        : RestaurantRegistrationGrpc.RestaurantRegistrationGrpcClient
    {
        public override AsyncUnaryCall<RestaurantRegistrationReceipt> CreateAsync(
            RestaurantRegistrationCreateRequest request, CallOptions options)
        {
            return Wrap(new RestaurantRegistrationReceipt
            {
                RegistrationId = registrationId.ToString(),
                Status = "Pending"
            });
        }

        public override AsyncUnaryCall<RestaurantRegistrationReceipt> ApproveAsync(
            IdRequest request, CallOptions options)
        {
            return Wrap(new RestaurantRegistrationReceipt
            {
                RegistrationId = registrationId.ToString(),
                Status = "Approved",
                RestaurantId = restaurantId.ToString()
            });
        }
    }

    private sealed class FakeRestaurantClient(Guid restaurantId) : RestaurantGrpc.RestaurantGrpcClient
    {
        private RestaurantInfo Build() => new()
        {
            RestaurantId = restaurantId.ToString(),
            RestaurantName = "Nha hang A",
            Address = "Dia chi A",
            Hotline = "0901234567",
            OpeningHours =
            {
                new OpeningHourInfo { DayOfWeek = 1, OpenAt = "08:00", CloseAt = "22:00" }
            }
        };

        public override AsyncUnaryCall<RestaurantInfo> CreateAsync(RestaurantInfo request, CallOptions options)
            => Wrap(Build());

        public override AsyncUnaryCall<RestaurantInfo> UpdateAsync(RestaurantInfo request, CallOptions options)
            => Wrap(Build());

        public override AsyncUnaryCall<RestaurantLogoUploadReply> UploadLogoAsync(
            RestaurantLogoUploadRequest request, CallOptions options)
            => Wrap(new RestaurantLogoUploadReply { LogoUrl = "https://example.test/logo.png" });
    }

    private sealed class RecordingHubContext<THub> : IHubContext<THub> where THub : Hub
    {
        public List<(string Group, string Method, object? Arg)> Sent { get; } = [];
        public IHubClients Clients => new RecordingClients(Sent);
        public IGroupManager Groups => throw new NotSupportedException();

        private sealed class RecordingClients(List<(string, string, object?)> sent) : IHubClients
        {
            public IClientProxy Group(string groupName) => new RecordingProxy(groupName, sent);
            public IClientProxy All => throw new NotSupportedException();
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
            public IClientProxy Client(string connectionId) => throw new NotSupportedException();
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
            public IClientProxy User(string userId) => throw new NotSupportedException();
            public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
        }

        private sealed class RecordingProxy(string groupName, List<(string, string, object?)> sent) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                sent.Add((groupName, method, args.FirstOrDefault()));
                return Task.CompletedTask;
            }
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
            => Task.CompletedTask;
    }

    private sealed class FakeHttpContextFeature(HttpContext context) : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; } = context;
    }

    private sealed class FakeHubCallerContext(HttpContext httpContext) : HubCallerContext
    {
        private readonly IFeatureCollection _features = httpContext.Features;

        public override string ConnectionId => "conn-1";
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => httpContext.User;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features => _features;
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }
}

using System.Security.Claims;
using ApiGateway.Controllers.CatalogController;
using ApiGateway.DTOs.Catalog;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using Backend.Contracts.Catalog;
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

public sealed class MenuRealtimeTests
{
    [Fact]
    public async Task MenuRealtimePublisherBroadcastsToStaffTableSessionAndNotificationGroups()
    {
        var restaurantId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var staffHub = new RecordingHubContext<RestaurantStaffHub>();
        var sessionHub = new RecordingHubContext<TableSessionHub>();
        var notificationHub = new RecordingHubContext<NotificationHub>();
        var publicMenuHub = new RecordingHubContext<PublicMenuHub>();

        var publisher = new MenuRealtimePublisher(
            staffHub,
            sessionHub,
            notificationHub,
            NullLogger<MenuRealtimePublisher>.Instance,
            publicMenuHub);

        await publisher.PublishMenuUpdatedAsync(new MenuRealtimeEvent
        {
            RestaurantId = restaurantId,
            Action = "item_availability",
            ItemId = itemId,
            Availability = "OutOfStock"
        }, CancellationToken.None);

        Assert.Single(staffHub.Sent);
        Assert.Equal(RestaurantStaffHub.RestaurantGroup(restaurantId), staffHub.Sent[0].Group);
        Assert.Equal("MenuUpdated", staffHub.Sent[0].Method);

        Assert.Single(sessionHub.Sent);
        Assert.Equal(TableSessionHub.RestaurantMenuGroup(restaurantId), sessionHub.Sent[0].Group);
        Assert.Equal("MenuUpdated", sessionHub.Sent[0].Method);

        Assert.Single(notificationHub.Sent);
        Assert.Equal(NotificationHub.RestaurantMenuGroup(restaurantId), notificationHub.Sent[0].Group);
        Assert.Equal("MenuUpdated", notificationHub.Sent[0].Method);

        Assert.Single(publicMenuHub.Sent);
        Assert.Equal(PublicMenuHub.RestaurantMenuGroup(restaurantId), publicMenuHub.Sent[0].Group);
        Assert.Equal("MenuUpdated", publicMenuHub.Sent[0].Method);
    }

    [Fact]
    public async Task TableSessionHubJoinsAndLeavesRestaurantMenuGroupWhenAccessResolves()
    {
        var sessionId = Guid.NewGuid();
        var restaurantId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = $"guest_access_{sessionId:N}=guest-token";
        httpContext.Features.Set<IHttpContextFeature>(new FakeHttpContextFeature(httpContext));

        var groups = new FakeGroupManager();
        var hub = new TableSessionHub(
            new FakeGuestAccessClient(sessionId),
            new FakeRestaurantAccessClient(restaurantId))
        {
            Context = new FakeHubCallerContext(httpContext),
            Groups = groups
        };

        await hub.JoinTableSession(sessionId);

        Assert.Equal(2, groups.Added.Count);
        Assert.Contains(("conn-1", TableSessionHub.GroupName(sessionId)), groups.Added);
        Assert.Contains(("conn-1", TableSessionHub.RestaurantMenuGroup(restaurantId)), groups.Added);

        await hub.LeaveTableSession(sessionId);

        Assert.Equal(2, groups.Removed.Count);
        Assert.Contains(("conn-1", TableSessionHub.GroupName(sessionId)), groups.Removed);
        Assert.Contains(("conn-1", TableSessionHub.RestaurantMenuGroup(restaurantId)), groups.Removed);
    }

    [Fact]
    public async Task NotificationHubJoinsAndLeavesRestaurantMenuGroup()
    {
        var restaurantId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        var groups = new FakeGroupManager();
        var hub = new NotificationHub(null!, NullLogger<NotificationHub>.Instance)
        {
            Context = new FakeHubCallerContext(httpContext),
            Groups = groups
        };

        await hub.JoinRestaurantMenu(restaurantId);
        await hub.LeaveRestaurantMenu(restaurantId);

        Assert.Single(groups.Added);
        Assert.Equal(("conn-1", NotificationHub.RestaurantMenuGroup(restaurantId)), groups.Added[0]);
        Assert.Single(groups.Removed);
        Assert.Equal(("conn-1", NotificationHub.RestaurantMenuGroup(restaurantId)), groups.Removed[0]);
    }

    [Fact]
    public async Task PublicMenuHubJoinsAndLeavesRestaurantMenuGroupWithoutAuth()
    {
        var restaurantId = Guid.NewGuid();
        var httpContext = new DefaultHttpContext();
        var groups = new FakeGroupManager();
        var hub = new PublicMenuHub
        {
            Context = new FakeHubCallerContext(httpContext),
            Groups = groups
        };

        await hub.JoinRestaurantMenu(restaurantId);
        await hub.LeaveRestaurantMenu(restaurantId);

        Assert.Single(groups.Added);
        Assert.Equal(("conn-1", PublicMenuHub.RestaurantMenuGroup(restaurantId)), groups.Added[0]);
        Assert.Single(groups.Removed);
        Assert.Equal(("conn-1", PublicMenuHub.RestaurantMenuGroup(restaurantId)), groups.Removed[0]);
    }

    [Fact]
    public async Task CatalogControllersPublishMenuUpdatedEvents()
    {
        var restaurantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var priceId = Guid.NewGuid();
        var optionGroupId = Guid.NewGuid();
        var optionId = Guid.NewGuid();

        var kitchenPublisher = new RecordingKitchenPublisher();
        var menuPublisher = new RecordingMenuPublisher();
        var resolver = new StaticScopeResolver(restaurantId);
        var settings = Options.Create(new CatalogClientSettings { TimeoutSeconds = 10 });
        var controllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var itemController = new ItemController(
            new FakeItemGrpcClient(categoryId, itemId),
            kitchenPublisher,
            resolver,
            settings,
            menuPublisher)
        {
            ControllerContext = controllerContext
        };
        await itemController.Create(new CreateItemDTO { CategoryId = categoryId, ItemName = "Pho" }, CancellationToken.None);
        await itemController.Update(itemId, new UpdateItemDTO { CategoryId = categoryId, ItemName = "Pho Bo", Version = "v1" }, CancellationToken.None);
        await itemController.SetStatus(itemId, new SetItemStatusDTO { Availability = "OutOfStock", Version = "v1" }, CancellationToken.None);

        var categoryController = new CategoryController(
            new FakeCategoryGrpcClient(categoryId), settings, menuPublisher, resolver)
        {
            ControllerContext = controllerContext
        };
        await categoryController.Create(new CreateCategoryDTO { CategoryName = "Mon chinh" }, CancellationToken.None);
        await categoryController.SetStatus(categoryId, new SetCategoryStatusDTO { IsActive = false }, CancellationToken.None);
        await categoryController.Delete(categoryId, CancellationToken.None);

        var priceController = new PriceController(
            new FakePriceGrpcClient(priceId, itemId), settings, menuPublisher, resolver)
        {
            ControllerContext = controllerContext
        };
        await priceController.Create(new CreatePriceDTO { ItemId = itemId, Channel = "DineIn", Amount = 50000, EffectiveFrom = "2026-01-01T00:00:00Z" }, CancellationToken.None);
        await priceController.Replace(priceId, new ReplacePriceDTO { Amount = 55000 }, CancellationToken.None);
        await priceController.Delete(priceId, CancellationToken.None);

        var optionController = new OptionController(
            new FakeOptionGrpcClient(optionGroupId, optionId), settings, menuPublisher, resolver)
        {
            ControllerContext = controllerContext
        };
        await optionController.SetStatus(optionId, new SetOptionStatusDTO { Availability = "OutOfStock" }, CancellationToken.None);

        var groupController = new OptionGroupController(
            new FakeOptionGroupGrpcClient(optionGroupId), settings, menuPublisher, resolver)
        {
            ControllerContext = controllerContext
        };
        await groupController.Create(new CreateOptionGroupDTO { OptionGroupName = "Size" }, CancellationToken.None);

        var linkController = new ItemOptionGroupController(
            new FakeItemOptionGroupGrpcClient(itemId, optionGroupId), settings, menuPublisher, resolver)
        {
            ControllerContext = controllerContext
        };
        await linkController.Create(itemId, new CreateItemOptionGroupDTO { OptionGroupId = optionGroupId }, CancellationToken.None);

        Assert.Equal(
            [
                "item_created",
                "item_updated",
                "item_availability",
                "category_created",
                "category_status",
                "category_deleted",
                "price_changed",
                "price_changed",
                "price_changed",
                "option_availability",
                "option_group_updated",
                "item_options_updated"
            ],
            menuPublisher.Events.Select(e => e.Action).ToArray());

        Assert.All(menuPublisher.Events, e => Assert.Equal(restaurantId, e.RestaurantId));
        Assert.Equal("OutOfStock", menuPublisher.Events[2].Availability);
        Assert.Equal(itemId, menuPublisher.Events[2].ItemId);
        Assert.Equal("OutOfStock", menuPublisher.Events[9].Availability);
        Assert.Equal(optionId, menuPublisher.Events[9].OptionId);
        Assert.Single(kitchenPublisher.Events);
        Assert.Equal("item_availability", kitchenPublisher.Events[0].Action);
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

    private sealed class RecordingMenuPublisher : IMenuRealtimePublisher
    {
        public List<MenuRealtimeEvent> Events { get; } = [];

        public Task PublishMenuUpdatedAsync(MenuRealtimeEvent payload, CancellationToken ct)
        {
            Events.Add(payload);
            return Task.CompletedTask;
        }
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

    private sealed class FakeGuestAccessClient(Guid sessionId) : GuestAccessGrpc.GuestAccessGrpcClient
    {
        public override AsyncUnaryCall<GuestAccessReply> GetMeAsync(GuestAccessRequest request, CallOptions options)
        {
            return Wrap(new GuestAccessReply { TableSessionId = sessionId.ToString() });
        }
    }

    private sealed class FakeRestaurantAccessClient(Guid restaurantId) : RestaurantAccessGrpc.RestaurantAccessGrpcClient
    {
        public override AsyncUnaryCall<RestaurantDataScopeReply> ResolveDataScopeAsync(
            RestaurantDataScopeRequest request, CallOptions options)
        {
            return Wrap(new RestaurantDataScopeReply { RestaurantId = restaurantId.ToString() });
        }
    }

    private sealed class FakeItemGrpcClient(Guid categoryId, Guid itemId) : ItemGrpc.ItemGrpcClient
    {
        private ItemReply Build(string availability = "Available") => new()
        {
            IsSuccess = true,
            StatusCode = 200,
            Message = "OK",
            Result = new ItemInfo
            {
                ItemId = itemId.ToString(),
                CategoryId = categoryId.ToString(),
                CategoryName = "Main",
                ItemCode = "ITM-1",
                ItemName = "Pho",
                Availability = availability,
                Version = "v2"
            }
        };

        public override AsyncUnaryCall<ItemReply> CreateAsync(CreateItemRequest request, CallOptions options)
        {
            var reply = Build();
            reply.StatusCode = 201;
            return Wrap(reply);
        }

        public override AsyncUnaryCall<ItemReply> UpdateAsync(UpdateItemRequest request, CallOptions options) => Wrap(Build());

        public override AsyncUnaryCall<ItemReply> SetStatusAsync(SetItemStatusRequest request, CallOptions options)
            => Wrap(Build(request.Availability));
    }

    private sealed class FakeCategoryGrpcClient(Guid categoryId) : CategoryGrpc.CategoryGrpcClient
    {
        private CategoryReply Build(bool isActive = true) => new()
        {
            IsSuccess = true,
            StatusCode = 200,
            Message = "OK",
            Result = new CategoryInfo
            {
                CategoryId = categoryId.ToString(),
                CategoryCode = "CAT-1",
                CategoryName = "Mon chinh",
                IsActive = isActive
            }
        };

        public override AsyncUnaryCall<CategoryReply> CreateAsync(CreateCategoryRequest request, CallOptions options)
        {
            var reply = Build();
            reply.StatusCode = 201;
            return Wrap(reply);
        }

        public override AsyncUnaryCall<CategoryReply> SetStatusAsync(SetCategoryStatusRequest request, CallOptions options)
            => Wrap(Build(request.IsActive));

        public override AsyncUnaryCall<CategoryReply> DeleteAsync(CategoryIdRequest request, CallOptions options) => Wrap(Build());
    }

    private sealed class FakePriceGrpcClient(Guid priceId, Guid itemId) : PriceGrpc.PriceGrpcClient
    {
        private PriceReply Build() => new()
        {
            IsSuccess = true,
            StatusCode = 200,
            Message = "OK",
            Result = new PriceInfo
            {
                PriceId = priceId.ToString(),
                ItemId = itemId.ToString(),
                Channel = "DineIn",
                Amount = "50000",
                EffectiveFrom = "2026-01-01T00:00:00+00:00"
            }
        };

        public override AsyncUnaryCall<PriceReply> CreateAsync(CreatePriceRequest request, CallOptions options)
        {
            var reply = Build();
            reply.StatusCode = 201;
            return Wrap(reply);
        }

        public override AsyncUnaryCall<PriceReply> ReplaceAsync(ReplacePriceRequest request, CallOptions options) => Wrap(Build());

        public override AsyncUnaryCall<PriceReply> DeleteAsync(DeletePriceRequest request, CallOptions options) => Wrap(Build());
    }

    private sealed class FakeOptionGrpcClient(Guid optionGroupId, Guid optionId) : OptionGrpc.OptionGrpcClient
    {
        public override AsyncUnaryCall<OptionReply> SetStatusAsync(SetOptionStatusRequest request, CallOptions options)
        {
            return Wrap(new OptionReply
            {
                IsSuccess = true,
                StatusCode = 200,
                Message = "OK",
                Result = new OptionInfo
                {
                    OptionId = optionId.ToString(),
                    OptionGroupId = optionGroupId.ToString(),
                    OptionName = "Them trung",
                    ExtraPrice = "10000",
                    Availability = request.Availability
                }
            });
        }
    }

    private sealed class FakeOptionGroupGrpcClient(Guid optionGroupId) : OptionGroupGrpc.OptionGroupGrpcClient
    {
        public override AsyncUnaryCall<OptionGroupReply> CreateAsync(CreateOptionGroupRequest request, CallOptions options)
        {
            return Wrap(new OptionGroupReply
            {
                IsSuccess = true,
                StatusCode = 201,
                Message = "OK",
                Result = new OptionGroupInfo
                {
                    OptionGroupId = optionGroupId.ToString(),
                    OptionGroupName = "Size"
                }
            });
        }
    }

    private sealed class FakeItemOptionGroupGrpcClient(Guid itemId, Guid optionGroupId) : ItemOptionGroupGrpc.ItemOptionGroupGrpcClient
    {
        public override AsyncUnaryCall<ItemOptionGroupReply> CreateAsync(CreateItemOptionGroupRequest request, CallOptions options)
        {
            return Wrap(new ItemOptionGroupReply
            {
                IsSuccess = true,
                StatusCode = 201,
                Message = "OK",
                Result = new ItemOptionGroupInfo
                {
                    ItemId = itemId.ToString(),
                    OptionGroupId = optionGroupId.ToString(),
                    OptionGroupName = "Size",
                    MinSelection = 0,
                    MaxSelection = 1
                }
            });
        }
    }

    private sealed class RecordingHubContext<THub> : IHubContext<THub> where THub : Hub
    {
        private readonly RecordingClients _clients;

        public RecordingHubContext()
        {
            _clients = new RecordingClients(Sent);
        }

        public List<(string Group, string Method, object? Arg)> Sent { get; } = [];

        public IHubClients Clients => _clients;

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
        public List<(string ConnectionId, string GroupName)> Removed { get; } = [];

        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Added.Add((connectionId, groupName));
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Removed.Add((connectionId, groupName));
            return Task.CompletedTask;
        }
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

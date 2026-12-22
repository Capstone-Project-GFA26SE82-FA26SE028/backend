using Backend.Contracts.Ordering;
using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Ordering.API.GrpcServices;
using Ordering.BLL.Interfaces;
using Ordering.Common.DTOs;
using RestaurantIsolation;
using Shared.Persistence.RestaurantIsolation;
using Xunit;

namespace Ordering.Tests;

public sealed class PopularItemsScopeTests
{
    [Fact]
    public async Task PublicTakeawayPopularItemsAllowsUnauthenticatedReadAndBlocksCustomerRefSpoofing()
    {
        var restaurantId = Guid.NewGuid();
        var scope = new RestaurantDataScope();
        var httpContext = new DefaultHttpContext();
        var http = new HttpContextAccessor
        {
            HttpContext = httpContext
        };
        var interceptor = new RestaurantScopeInterceptor(
            new RestaurantAccessGrpc.RestaurantAccessGrpcClient(new UnauthenticatedScopeInvoker()),
            scope,
            http);

        var headers = new Metadata
        {
            { "x-restaurant-id", restaurantId.ToString() }
        };
        var publicRequest = new PopularItemsRequest
        {
            Limit = 10,
            Days = 30
        };

        var reply = await interceptor.UnaryServerHandler(
            publicRequest,
            new InterceptorCallContext("/ordering.OrderGrpc/GetPopularItems", headers),
            (_, _) => Task.FromResult(new PopularItemsReply
            {
                RestaurantId = restaurantId.ToString()
            }));

        Assert.Equal(restaurantId.ToString(), reply.RestaurantId);
        Assert.Equal(restaurantId, scope.RestaurantId);
        Assert.Equal(restaurantId.ToString(), httpContext.Request.Headers["x-restaurant-id"].ToString());

        var spoofedRequest = new PopularItemsRequest
        {
            Limit = 10,
            Days = 30,
            CustomerRef = Guid.NewGuid().ToString()
        };
        var spoofError = await Assert.ThrowsAsync<RpcException>(() => interceptor.UnaryServerHandler(
            spoofedRequest,
            new InterceptorCallContext("/ordering.OrderGrpc/GetPopularItems", headers),
            (_, _) => Task.FromResult(new PopularItemsReply())));
        Assert.Equal(StatusCode.Unauthenticated, spoofError.StatusCode);
    }

    [Fact]
    public async Task OrderGrpcServiceGetPopularItemsHandlesEmptyTakeawaySession()
    {
        var restaurantId = Guid.NewGuid();
        var scope = new RestaurantDataScope();
        scope.Select(restaurantId);
        var stubService = new StubPopularOrderService();
        var grpcService = new OrderGrpcService(stubService, scope);

        var reply = await grpcService.GetPopularItems(
            new PopularItemsRequest
            {
                Limit = 10,
                Days = 30
            },
            new InterceptorCallContext("/ordering.OrderGrpc/GetPopularItems", new Metadata()));

        Assert.Equal(Guid.Empty, stubService.LastSessionId);
        Assert.Equal(string.Empty, stubService.LastGuestToken);
        Assert.Equal(restaurantId, stubService.LastScopedRestaurantId);
        Assert.Equal(restaurantId.ToString(), reply.RestaurantId);

        await Assert.ThrowsAsync<FormatException>(() => grpcService.GetPopularItems(
            new PopularItemsRequest
            {
                Access = new OrderingAccess
                {
                    TableSessionId = "not-a-guid"
                },
                Limit = 10,
                Days = 30
            },
            new InterceptorCallContext("/ordering.OrderGrpc/GetPopularItems", new Metadata())));
    }

    private sealed class StubPopularOrderService : IOrderService
    {
        public Guid LastSessionId { get; private set; } = Guid.NewGuid();
        public string? LastGuestToken { get; private set; }
        public Guid? LastScopedRestaurantId { get; private set; }

        public Task<PopularItemsResultDTO> GetPopularItems(
            Guid sessionId,
            string guestToken,
            Guid? scopedRestaurantId,
            Guid? customerRef,
            int limit,
            int days,
            CancellationToken ct)
        {
            LastSessionId = sessionId;
            LastGuestToken = guestToken;
            LastScopedRestaurantId = scopedRestaurantId;
            return Task.FromResult(new PopularItemsResultDTO(
                scopedRestaurantId ?? Guid.Empty,
                [],
                [],
                false,
                null));
        }

        public Task<(OrderDTO Order, bool Created)> Create(Guid sessionId, string key, CreateOrderDTO request, string guestToken, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> GetById(Guid sessionId, Guid id, string guestToken, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<List<OrderDTO>> GetAll(Guid sessionId, int page, int pageSize, string guestToken, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> Confirm(Guid sessionId, Guid id, string version, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<(OrderDTO Order, bool Created)> CreateTakeaway(Guid restaurantId, string key, SubmitTakeawayDTO request, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<(List<OrderDTO> Items, int TotalCount)> GetMyTakeawayOrders(string? status, int page, int pageSize, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> GetTakeawayById(Guid restaurantId, Guid id, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<List<OrderDTO>> GetAllTakeaway(Guid restaurantId, string? status, int page, int pageSize, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> CollectTakeaway(Guid restaurantId, Guid id, string version, string pickupCode, bool handoverConfirmed, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> CancelTakeaway(Guid restaurantId, Guid id, string version, CancellationToken ct, string? reason = null)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> AcceptTakeaway(Guid restaurantId, Guid id, string version, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> RejectTakeaway(Guid restaurantId, Guid id, string version, string reason, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task ReconcileTakeaway(CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyList<TakeawayRealtimeUpdateDTO>> ReconcileTakeawayWithUpdates(CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyList<TakeawayRealtimeUpdateDTO>> ReconcileTakeawayDeliveries(CancellationToken ct, DateTime? staleBefore = null)
        {
            throw new NotImplementedException();
        }

        public Task<RefundAccountDTO> GetRefundAccount(Guid restaurantId, Guid id, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<RefundAccountDTO> SaveRefundAccount(Guid restaurantId, Guid id, RefundAccountDTO request, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> VerifyTakeawayRefund(Guid restaurantId, Guid id, byte[] receiptImage, string? reference, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<TakeawayDeliveryQuoteDTO> QuoteTakeawayDelivery(Guid restaurantId, TakeawayDeliveryQuoteRequestDTO request, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> DispatchTakeawayDelivery(Guid restaurantId, Guid id, string version, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> SyncTakeawayDelivery(Guid restaurantId, Guid id, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> CancelTakeawayDelivery(Guid restaurantId, Guid id, string version, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<LalamoveWebhookResultDTO> ProcessLalamoveWebhook(string rawBody, string requestPath, CancellationToken ct)
        {
            throw new NotImplementedException();
        }

        public Task<OrderDTO> ServeItem(Guid sessionId, Guid id, Guid orderItemId, string? version, CancellationToken ct)
        {
            throw new NotImplementedException();
        }
    }

    private sealed class UnauthenticatedScopeInvoker : CallInvoker
    {
        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
            Method<TRequest, TResponse> method,
            string? host,
            CallOptions options,
            TRequest request)
        {
            return new AsyncUnaryCall<TResponse>(
                Task.FromException<TResponse>(new RpcException(new Status(StatusCode.Unauthenticated, "Unauthenticated"))),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () =>
                {
                });
        }

        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }

        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            throw new NotSupportedException();
        }

        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options)
        {
            throw new NotSupportedException();
        }

        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class InterceptorCallContext(string method, Metadata requestHeaders) : ServerCallContext
    {
        protected override string MethodCore => method;
        protected override string HostCore => "localhost";
        protected override string PeerCore => "localhost";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);
        protected override Metadata RequestHeadersCore => requestHeaders;
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore { get; } = new();
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(null, new Dictionary<string, List<AuthProperty>>());

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
        {
            throw new NotSupportedException();
        }

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders)
        {
            return Task.CompletedTask;
        }
    }
}

using Backend.Contracts.Customer;
using Customer.API.GrpcServices;
using Customer.BLL.Implements;
using Customer.Common.DTOs;
using Customer.Common.Exceptions;
using Customer.DAL.Implements;
using Customer.DAL.Models;
using Grpc.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.RestaurantIsolation;
using Shared.Persistence.UnitOfWorks;
using Xunit;

namespace Customer.Tests;

public sealed class FeedbackTests
{
    [Fact]
    public async Task SubmitFeedback_ValidPayload_CreatesFeedbackWithItems()
    {
        using var fixture = new CustomerTestFixture();

        var orderId = Guid.NewGuid();
        var item1 = Guid.NewGuid();
        var item2 = Guid.NewGuid();
        var token = await fixture.FeedbackService.CreateFeedbackAccess(orderId, default);

        var result = await fixture.FeedbackService.SubmitFeedback(new SubmitFeedbackDTO
        {
            OrderRef = orderId,
            AccessToken = token,
            Star = 5,
            Comment = "Đồ ăn rất ngon và nóng sốt!",
            Items = new List<FeedbackItemDTO>
            {
                new FeedbackItemDTO { OrderItemRef = item1, Star = 5, Comment = "Cơm gà da giòn rụm" },
                new FeedbackItemDTO { OrderItemRef = item2, Star = 4, Comment = "Trà sữa đậm vị" }
            }
        }, default);

        Assert.NotNull(result);
        Assert.Equal(orderId, result.OrderRef);
        Assert.Equal(5, result.Star);
        Assert.Equal(2, result.Items.Count);

        var retrieved = await fixture.FeedbackService.GetByOrder(orderId, default);
        Assert.NotNull(retrieved);
        Assert.Equal("Đồ ăn rất ngon và nóng sốt!", retrieved.Comment);
    }

    [Fact]
    public async Task SubmitFeedback_DuplicateOrder_ThrowsConflictCustomerException()
    {
        using var fixture = new CustomerTestFixture();

        var orderId = Guid.NewGuid();
        var token = await fixture.FeedbackService.CreateFeedbackAccess(orderId, default);

        await fixture.FeedbackService.SubmitFeedback(new SubmitFeedbackDTO
        {
            OrderRef = orderId,
            AccessToken = token,
            Star = 5,
            Comment = "Lần 1"
        }, default);

        // Submit again on same order
        var ex = await Assert.ThrowsAsync<CustomerException>(() => fixture.FeedbackService.SubmitFeedback(new SubmitFeedbackDTO
        {
            OrderRef = orderId,
            Star = 4,
            Comment = "Lần 2"
        }, default));

        Assert.Equal(409, ex.StatusCode);
    }

    [Fact]
    public async Task SubmitFeedback_InvalidStar_ThrowsBadRequest()
    {
        using var fixture = new CustomerTestFixture();

        var orderId = Guid.NewGuid();

        var ex0 = await Assert.ThrowsAsync<CustomerException>(() => fixture.FeedbackService.SubmitFeedback(new SubmitFeedbackDTO
        {
            OrderRef = orderId,
            Star = 0
        }, default));

        Assert.Equal(400, ex0.StatusCode);

        var ex6 = await Assert.ThrowsAsync<CustomerException>(() => fixture.FeedbackService.SubmitFeedback(new SubmitFeedbackDTO
        {
            OrderRef = orderId,
            Star = 6
        }, default));

        Assert.Equal(400, ex6.StatusCode);
    }

    [Fact]
    public async Task GetSummary_CalculatesAverageAndDistributionAccurately()
    {
        using var fixture = new CustomerTestFixture();

        foreach (var star in new[] { 5, 5, 4, 2 })
        {
            var orderId = Guid.NewGuid();
            var token = await fixture.FeedbackService.CreateFeedbackAccess(orderId, default);
            await fixture.FeedbackService.SubmitFeedback(new SubmitFeedbackDTO
            {
                OrderRef = orderId,
                AccessToken = token,
                Star = star
            }, default);
        }

        var summary = await fixture.FeedbackService.GetSummary(default);

        Assert.Equal(4, summary.TotalFeedbacks);
        // (5 + 5 + 4 + 2) / 4 = 16 / 4 = 4.0
        Assert.Equal(4.0, summary.AverageRating);
        Assert.Equal(2, summary.Star5Count);
        Assert.Equal(1, summary.Star4Count);
        Assert.Equal(0, summary.Star3Count);
        Assert.Equal(1, summary.Star2Count);
        Assert.Equal(0, summary.Star1Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WrongOrExpiredTokenCannotCreateFeedback(bool expired)
    {
        using var fixture = new CustomerTestFixture();
        var orderId = Guid.NewGuid();
        var token = await fixture.FeedbackService.CreateFeedbackAccess(orderId, default);
        if (expired)
        {
            fixture.Db.FeedbackAccesses.Single().ExpiredAt = fixture.Clock.GetUtcNow().UtcDateTime.AddMinutes(-1);
            await fixture.Db.SaveChangesAsync();
        }

        var error = await Assert.ThrowsAsync<CustomerException>(() => fixture.FeedbackService.SubmitFeedback(new SubmitFeedbackDTO
        {
            OrderRef = orderId,
            AccessToken = expired ? token : new string('0', 64),
            Star = 5
        }, default));
        Assert.Equal(401, error.StatusCode);
        Assert.Empty(fixture.Db.Feedbacks);
    }

    [Fact]
    public async Task CreateAccessWithExpiryAndOrderStatusesTrackReviewedStateAndBlockDuplicates()
    {
        using var fixture = new CustomerTestFixture();
        var reviewedOrder = Guid.NewGuid();
        var pendingOrder = Guid.NewGuid();

        var created = await fixture.FeedbackService.CreateFeedbackAccessWithExpiry(reviewedOrder, default);
        Assert.Equal(64, created.AccessToken.Length);
        Assert.True(created.ExpiresAt > fixture.Clock.GetUtcNow().UtcDateTime.AddDays(6));

        var beforeStatuses = await fixture.FeedbackService.GetOrderStatuses([reviewedOrder, pendingOrder], default);
        Assert.Equal(2, beforeStatuses.Count);
        Assert.All(beforeStatuses, item => Assert.False(item.HasFeedback));

        var submitted = await fixture.FeedbackService.SubmitFeedback(new SubmitFeedbackDTO
        {
            OrderRef = reviewedOrder,
            AccessToken = created.AccessToken,
            Star = 5,
            Comment = "Rất ngon"
        }, default);

        var afterStatuses = await fixture.FeedbackService.GetOrderStatuses([reviewedOrder, pendingOrder], default);
        var reviewedStatus = afterStatuses.Single(item => item.OrderRef == reviewedOrder);
        var pendingStatus = afterStatuses.Single(item => item.OrderRef == pendingOrder);
        Assert.True(reviewedStatus.HasFeedback);
        Assert.Equal(submitted.FeedbackId, reviewedStatus.FeedbackId);
        Assert.NotNull(reviewedStatus.SubmittedAt);
        Assert.False(pendingStatus.HasFeedback);
        Assert.Null(pendingStatus.FeedbackId);

        var duplicateAccess = await Assert.ThrowsAsync<CustomerException>(
            () => fixture.FeedbackService.CreateFeedbackAccessWithExpiry(reviewedOrder, default));
        Assert.Equal(409, duplicateAccess.StatusCode);
    }

    [Fact]
    public void CustomerMappingMapFeedback_AllowsNullCustomerAndNullComments()
    {
        var dto = new FeedbackDTO
        {
            FeedbackId = Guid.NewGuid(),
            OrderRef = Guid.NewGuid(),
            CustomerId = null,
            CustomerName = null,
            Star = 5,
            Comment = null,
            SubmittedAt = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc),
            Items =
            [
                new FeedbackItemDTO
                {
                    OrderItemRef = Guid.NewGuid(),
                    Star = 4,
                    Comment = null
                }
            ]
        };

        var mapped = CustomerMapping.Map(dto);
        Assert.Equal(dto.FeedbackId.ToString(), mapped.FeedbackId);
        Assert.Equal(dto.OrderRef.ToString(), mapped.OrderRef);
        Assert.False(mapped.HasCustomerId);
        Assert.False(mapped.HasCustomerName);
        Assert.False(mapped.HasComment);
        var item = Assert.Single(mapped.Items);
        Assert.Equal(dto.Items[0].OrderItemRef.ToString(), item.OrderItemRef);
        Assert.Equal(4, item.Star);
        Assert.False(item.HasComment);
    }

    [Fact]
    public async Task FeedbackGrpcSubmit_WalkInGuestWithoutCustomerId_ReturnsFeedbackInfoAndBlocksDuplicate()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CustomerDbContext>()
            .UseSqlite(connection)
            .Options;
        var restaurantId = Guid.NewGuid();
        var orderRef = Guid.NewGuid();
        var itemRef = Guid.NewGuid();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero));

        await using (var init = new CustomerDbContext(options))
        {
            await init.Database.EnsureCreatedAsync();
        }

        string accessToken;
        var createScope = new RestaurantDataScope();
        await using (var createDb = new CustomerDbContext(options, createScope))
        {
            var grpc = MakeGrpc(createDb, createScope, clock);
            var accessReply = await grpc.CreateAccess(new FeedbackAccessRequest
            {
                OrderRef = orderRef.ToString(),
                RestaurantId = restaurantId.ToString()
            }, new TestServerCallContext());
            accessToken = accessReply.AccessToken;
            Assert.Equal(64, accessToken.Length);
        }

        var submitScope = new RestaurantDataScope();
        await using (var submitDb = new CustomerDbContext(options, submitScope))
        {
            var grpc = MakeGrpc(submitDb, submitScope, clock);
            var submitRequest = new SubmitFeedbackRequest
            {
                OrderRef = orderRef.ToString(),
                AccessToken = accessToken,
                Star = 5
            };
            submitRequest.Items.Add(new FeedbackItemInfo
            {
                OrderItemRef = itemRef.ToString(),
                Star = 5
            });

            var reply = await grpc.Submit(submitRequest, new TestServerCallContext());
            Assert.Equal(orderRef.ToString(), reply.OrderRef);
            Assert.Equal(5, reply.Star);
            Assert.False(reply.HasCustomerId);
            Assert.False(reply.HasCustomerName);
            Assert.False(reply.HasComment);
            var itemReply = Assert.Single(reply.Items);
            Assert.Equal(itemRef.ToString(), itemReply.OrderItemRef);
            Assert.False(itemReply.HasComment);
        }

        var duplicateScope = new RestaurantDataScope();
        await using (var duplicateDb = new CustomerDbContext(options, duplicateScope))
        {
            var grpc = MakeGrpc(duplicateDb, duplicateScope, clock);
            var duplicateError = await Assert.ThrowsAsync<RpcException>(() => grpc.Submit(new SubmitFeedbackRequest
            {
                OrderRef = orderRef.ToString(),
                AccessToken = accessToken,
                Star = 4
            }, new TestServerCallContext()));
            Assert.Equal(StatusCode.AlreadyExists, duplicateError.StatusCode);
        }
    }

    private static FeedbackGrpcService MakeGrpc(CustomerDbContext db, RestaurantDataScope scope, TimeProvider clock)
    {
        var transaction = new CustomerTransaction(new UnitOfWork<CustomerDbContext>(db));
        var feedbackService = new FeedbackService(
            new FeedbackRepository(db),
            new CustomerRepository(db),
            transaction,
            clock);
        return new FeedbackGrpcService(feedbackService, db, scope, clock);
    }

    private sealed class TestServerCallContext : ServerCallContext
    {
        protected override string MethodCore => "/customer.FeedbackGrpc/Submit";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);
        protected override Metadata RequestHeadersCore { get; } = new();
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore { get; } = new();
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(string.Empty, new Dictionary<string, List<AuthProperty>>());
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}


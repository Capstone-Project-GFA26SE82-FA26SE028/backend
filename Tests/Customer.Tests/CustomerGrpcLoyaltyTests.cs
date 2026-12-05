using Backend.Contracts.Customer;
using Customer.API.GrpcServices;
using Customer.BLL.Implements;
using Customer.DAL.Implements;
using Customer.DAL.Models;
using Grpc.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.RestaurantIsolation;
using Shared.Persistence.UnitOfWorks;
using Xunit;

namespace Customer.Tests;

public sealed class CustomerGrpcLoyaltyTests
{
    [Fact]
    public async Task EarnPoints_WithUnselectedRestaurantScope_ResolvesCustomerRestaurantAndCreatesSingleLoyaltyEntry()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CustomerDbContext>().UseSqlite(connection).Options;
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var restaurantA = Guid.NewGuid();
        var restaurantB = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var billId = Guid.NewGuid();

        await SeedRestaurantAsync(options, restaurantA, spendPerPoint: 1000m, customerId: customerId, phone: "0789789789", clock: clock);
        await SeedRestaurantAsync(options, restaurantB, spendPerPoint: 50000m, customerId: null, phone: null, clock: clock);

        var earnScope = new RestaurantDataScope();
        await using (var earnDb = new TestScopedCustomerDbContext(options, earnScope))
        {
            var grpc = MakeGrpc(earnDb, earnScope, clock);
            var reply = await grpc.EarnPoints(new EarnPointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = billId.ToString(),
                FinalAmount = "19440"
            }, CreateContext("/customer.CustomerGrpc/EarnPoints", restaurantA));

            Assert.Equal(19, reply.PointsEarned);
            Assert.Equal(19, reply.NewTotalPoints);
        }

        // Calling EarnPoints again for the same bill must be idempotent.
        var retryScope = new RestaurantDataScope();
        await using (var retryDb = new TestScopedCustomerDbContext(options, retryScope))
        {
            var grpc = MakeGrpc(retryDb, retryScope, clock);
            var retryReply = await grpc.EarnPoints(new EarnPointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = billId.ToString(),
                FinalAmount = "19440"
            }, CreateContext("/customer.CustomerGrpc/EarnPoints", restaurantA));

            Assert.Equal(19, retryReply.PointsEarned);
            Assert.Equal(19, retryReply.NewTotalPoints);
            Assert.False(retryReply.TierUpgraded);
        }

        var readScope = new RestaurantDataScope();
        readScope.Select(restaurantA);
        await using (var readDb = new TestScopedCustomerDbContext(options, readScope))
        {
            var entries = await readDb.LoyaltyEntries.ToListAsync();
            var entry = Assert.Single(entries);
            Assert.Equal(customerId, entry.CustomerId);
            Assert.Equal(billId, entry.BillRef);
            Assert.Equal("Earn", entry.Type);
            Assert.Equal(19, entry.SignedPoint);
            Assert.Equal(19440m, entry.EligibleSpend);
            Assert.Equal(restaurantA, readDb.Entry(entry).Property<Guid?>("RestaurantId").CurrentValue);

            var grpc = MakeGrpc(readDb, readScope, clock);
            var profile = await grpc.GetByPhone(new PhoneRequest
            {
                Phone = "0789789789"
            }, CreateContext("/customer.CustomerGrpc/GetByPhone", restaurantA));

            Assert.Equal(19, profile.AvailablePoints);
            Assert.Equal("19440", profile.TotalSpent);
        }
    }

    [Fact]
    public async Task EarnPoints_WithoutRestaurantHeader_ResolvesOwningRestaurant()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CustomerDbContext>().UseSqlite(connection).Options;
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var restaurantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var billId = Guid.NewGuid();

        await SeedRestaurantAsync(options, restaurantId, spendPerPoint: 1000m, customerId: customerId, phone: "0789789789", clock: clock);

        var earnScope = new RestaurantDataScope();
        await using (var earnDb = new TestScopedCustomerDbContext(options, earnScope))
        {
            var grpc = MakeGrpc(earnDb, earnScope, clock);
            var reply = await grpc.EarnPoints(new EarnPointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = billId.ToString(),
                FinalAmount = "19440"
            }, CreateContext("/customer.CustomerGrpc/EarnPoints"));

            Assert.Equal(19, reply.PointsEarned);
            Assert.Equal(19, reply.NewTotalPoints);
        }
    }

    [Fact]
    public async Task EarnPoints_CrossRestaurantHeaderMismatch_ThrowsPermissionDenied()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CustomerDbContext>().UseSqlite(connection).Options;
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var restaurantA = Guid.NewGuid();
        var restaurantB = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        await SeedRestaurantAsync(options, restaurantA, spendPerPoint: 1000m, customerId: customerId, phone: "0789789789", clock: clock);
        await SeedRestaurantAsync(options, restaurantB, spendPerPoint: 1000m, customerId: null, phone: null, clock: clock);

        var scope = new RestaurantDataScope();
        await using (var db = new TestScopedCustomerDbContext(options, scope))
        {
            var grpc = MakeGrpc(db, scope, clock);
            var error = await Assert.ThrowsAsync<RpcException>(() => grpc.EarnPoints(new EarnPointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = Guid.NewGuid().ToString(),
                FinalAmount = "19440"
            }, CreateContext("/customer.CustomerGrpc/EarnPoints", restaurantB)));

            Assert.Equal(StatusCode.PermissionDenied, error.StatusCode);
            Assert.Empty(await db.LoyaltyEntries.IgnoreQueryFilters().ToListAsync());
        }
    }

    [Fact]
    public async Task EarnPoints_WhenRestaurantHasNoPolicy_CreatesDefaultPolicyAndSavesEntry()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CustomerDbContext>().UseSqlite(connection).Options;
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var restaurantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var billId = Guid.NewGuid();

        await SeedRestaurantAsync(options, restaurantId, spendPerPoint: null, customerId: customerId, phone: "0789789789", clock: clock);

        var scope = new RestaurantDataScope();
        await using (var db = new TestScopedCustomerDbContext(options, scope))
        {
            var grpc = MakeGrpc(db, scope, clock);
            var reply = await grpc.EarnPoints(new EarnPointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = billId.ToString(),
                FinalAmount = "19440"
            }, CreateContext("/customer.CustomerGrpc/EarnPoints", restaurantId));

            Assert.Equal(19, reply.PointsEarned);
            Assert.Equal(19, reply.NewTotalPoints);
        }

        var verifyScope = new RestaurantDataScope();
        verifyScope.Select(restaurantId);
        await using (var verifyDb = new TestScopedCustomerDbContext(options, verifyScope))
        {
            var policy = Assert.Single(await verifyDb.LoyaltyPolicies.ToListAsync());
            var entry = Assert.Single(await verifyDb.LoyaltyEntries.ToListAsync());
            Assert.Equal(policy.PolicyId, entry.PolicyId);
            Assert.Equal(19, entry.SignedPoint);
        }
    }

    [Fact]
    public async Task ReserveCommitAndCancelPoints_WithUnselectedScope_WorkAndCommitWithoutReservationIsNoOp()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<CustomerDbContext>().UseSqlite(connection).Options;
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var restaurantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var earnBillId = Guid.NewGuid();
        var redeemBillId = Guid.NewGuid();
        var cancelBillId = Guid.NewGuid();

        await SeedRestaurantAsync(options, restaurantId, spendPerPoint: 1000m, customerId: customerId, phone: "0789789789", clock: clock);

        // CommitPoints on a bill with no reservation should return cleanly without error.
        var emptyCommitScope = new RestaurantDataScope();
        await using (var db = new TestScopedCustomerDbContext(options, emptyCommitScope))
        {
            var grpc = MakeGrpc(db, emptyCommitScope, clock);
            await grpc.CommitPoints(new BillIdRequest
            {
                BillId = earnBillId.ToString()
            }, CreateContext("/customer.CustomerGrpc/CommitPoints", restaurantId));
        }

        var earnScope = new RestaurantDataScope();
        await using (var db = new TestScopedCustomerDbContext(options, earnScope))
        {
            var grpc = MakeGrpc(db, earnScope, clock);
            var earned = await grpc.EarnPoints(new EarnPointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = earnBillId.ToString(),
                FinalAmount = "50000"
            }, CreateContext("/customer.CustomerGrpc/EarnPoints", restaurantId));
            Assert.Equal(50, earned.PointsEarned);
        }

        var reserveScope = new RestaurantDataScope();
        await using (var db = new TestScopedCustomerDbContext(options, reserveScope))
        {
            var grpc = MakeGrpc(db, reserveScope, clock);
            var reserved = await grpc.ReservePoints(new ReservePointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = redeemBillId.ToString(),
                Points = 15
            }, CreateContext("/customer.CustomerGrpc/ReservePoints", restaurantId));
            Assert.Equal(15, reserved.ReservedPoints);
            Assert.Equal(35, reserved.RemainingPoints);
        }

        var commitScope = new RestaurantDataScope();
        await using (var db = new TestScopedCustomerDbContext(options, commitScope))
        {
            var grpc = MakeGrpc(db, commitScope, clock);
            await grpc.CommitPoints(new BillIdRequest
            {
                BillId = redeemBillId.ToString()
            }, CreateContext("/customer.CustomerGrpc/CommitPoints", restaurantId));
        }

        var reserveForCancelScope = new RestaurantDataScope();
        await using (var db = new TestScopedCustomerDbContext(options, reserveForCancelScope))
        {
            var grpc = MakeGrpc(db, reserveForCancelScope, clock);
            await grpc.ReservePoints(new ReservePointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = cancelBillId.ToString(),
                Points = 10
            }, CreateContext("/customer.CustomerGrpc/ReservePoints", restaurantId));
        }

        var cancelScope = new RestaurantDataScope();
        await using (var db = new TestScopedCustomerDbContext(options, cancelScope))
        {
            var grpc = MakeGrpc(db, cancelScope, clock);
            await grpc.CancelPoints(new BillIdRequest
            {
                BillId = cancelBillId.ToString()
            }, CreateContext("/customer.CustomerGrpc/CancelPoints", restaurantId));
        }

        var verifyScope = new RestaurantDataScope();
        verifyScope.Select(restaurantId);
        await using (var verifyDb = new TestScopedCustomerDbContext(options, verifyScope))
        {
            var grpc = MakeGrpc(verifyDb, verifyScope, clock);
            var profile = await grpc.GetByPhone(new PhoneRequest
            {
                Phone = "0789789789"
            }, CreateContext("/customer.CustomerGrpc/GetByPhone", restaurantId));

            Assert.Equal(35, profile.AvailablePoints);
            var cancelled = await verifyDb.PointReservations.SingleAsync(r => r.BillRef == cancelBillId);
            Assert.Equal("Cancelled", cancelled.Status);
        }
    }

    private static async Task SeedRestaurantAsync(
        DbContextOptions<CustomerDbContext> options,
        Guid restaurantId,
        decimal? spendPerPoint,
        Guid? customerId,
        string? phone,
        TimeProvider clock)
    {
        var seedScope = new RestaurantDataScope();
        seedScope.Select(restaurantId);
        await using var db = new TestScopedCustomerDbContext(options, seedScope);
        await db.Database.EnsureCreatedAsync();

        var tier = new LoyaltyTier
        {
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = "BRONZE",
            LoyaltyTierName = "Thành viên Đồng",
            RequiredSpend = 0m,
            DiscountPercent = 0m,
            RestaurantId = restaurantId
        };
        db.LoyaltyTiers.Add(tier);

        if (spendPerPoint.HasValue)
        {
            db.LoyaltyPolicies.Add(new LoyaltyPolicy
            {
                PolicyId = Guid.NewGuid(),
                Version = 1,
                SpendPerPoint = spendPerPoint.Value,
                MoneyPerRedeemedPoint = 100m,
                EffectiveFrom = clock.GetUtcNow().UtcDateTime.AddDays(-30),
                RestaurantId = restaurantId
            });
        }

        if (customerId.HasValue && !string.IsNullOrWhiteSpace(phone))
        {
            db.Customers.Add(new Customer.DAL.Models.Customer
            {
                CustomerId = customerId.Value,
                NormalizedPhone = phone,
                CustomerName = $"Khách {phone}",
                LoyaltyTierId = tier.LoyaltyTierId,
                RestaurantId = restaurantId
            });
        }

        await db.SaveChangesAsync();
    }

    private static CustomerGrpcService MakeGrpc(CustomerDbContext db, RestaurantDataScope scope, TimeProvider clock)
    {
        var transaction = new CustomerTransaction(new UnitOfWork<CustomerDbContext>(db));
        var service = new CustomerLoyaltyService(
            new CustomerRepository(db),
            new LoyaltyRepository(db, clock),
            transaction,
            clock,
            new CustomerTestFixture.TestLoyaltyManagerAccess());
        return new CustomerGrpcService(service, db, scope);
    }

    private static TestServerCallContext CreateContext(string method, Guid? restaurantId = null)
    {
        var headers = new Metadata();
        if (restaurantId.HasValue)
        {
            headers.Add("x-restaurant-id", restaurantId.Value.ToString());
        }

        return new TestServerCallContext(method, headers);
    }

    private sealed class TestScopedCustomerDbContext(DbContextOptions<CustomerDbContext> options, RestaurantDataScope scope)
        : CustomerDbContext(options, scope)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<Customer.DAL.Models.Customer>()
                .Property(x => x.Version)
                .IsRowVersion()
                .HasDefaultValue(new byte[8]);
        }
    }

    private sealed class TestServerCallContext(string method, Metadata headers) : ServerCallContext
    {
        protected override string MethodCore => method;
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);
        protected override Metadata RequestHeadersCore { get; } = headers;
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore { get; } = new();
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(string.Empty, new Dictionary<string, List<AuthProperty>>());
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}

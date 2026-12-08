using Billing.BLL.Implements;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Implements;
using Billing.DAL.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Persistence.UnitOfWorks;

namespace Billing.Tests;

public sealed class BillServiceTests
{
    [Fact]
    public async Task CustomerFromVerifiedSessionIsCopiedToNewBillAndMissingUnpaidBillCanRefreshIt()
    {
        await using var fixture = await BillFixture.Create();
        var first = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        Assert.Null(first.CustomerRef);
        var linkedCustomer = Guid.NewGuid();
        fixture.Source.Value.CustomerRef = linkedCustomer;
        Assert.Equal("Stale", (await fixture.Service.GetById(first.BillId, default)).SourceStatus);
        var refreshed = await fixture.Service.Refresh(first.BillId, default);
        Assert.Equal(linkedCustomer, refreshed.CustomerRef);
        fixture.Source.Value.CustomerRef = Guid.NewGuid();
        Assert.Equal(linkedCustomer, (await fixture.Service.Refresh(first.BillId, default)).CustomerRef);
        Assert.Empty(await fixture.Db.LoyaltySettlements.ToListAsync());
    }

    [Fact]
    public async Task NewBillKeepsLinkedSessionCustomerAndPaidHistoryCannotBeReassigned()
    {
        await using var fixture = await BillFixture.Create();
        var linkedCustomer = Guid.NewGuid();
        fixture.Source.Value.CustomerRef = linkedCustomer;
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        Assert.Equal(linkedCustomer, bill.CustomerRef);
        var stored = await fixture.Db.Bills.SingleAsync();
        stored.Status = "Paid";
        stored.PaidAt = DateTime.UtcNow;
        await fixture.Db.SaveChangesAsync();
        fixture.Source.Value.CustomerRef = Guid.NewGuid();
        await Status(409, () => fixture.Service.Refresh(bill.BillId, default));
        Assert.Equal(linkedCustomer, (await fixture.Db.Bills.AsNoTracking().SingleAsync()).CustomerRef);
        Assert.Empty(await fixture.Db.LoyaltySettlements.ToListAsync());
    }

    [Fact]
    public async Task TableTransferGuardBlocksEitherSessionOnceAnInvoiceExists()
    {
        await using var fixture = await BillFixture.Create();
        var source = fixture.Source.Value.TableSessionId;
        var target = Guid.NewGuid();
        Assert.True(await fixture.Service.CanTransfer(source, target, default));
        await fixture.Service.Create(source, default);
        Assert.False(await fixture.Service.CanTransfer(source, target, default));
        Assert.False(await fixture.Service.CanTransfer(target, source, default));
    }

    [Fact]
    public async Task CreationCopiesCustomerRefFromSource()
    {
        await using var fixture = await BillFixture.Create();
        var customerId = Guid.NewGuid();
        fixture.Source.Value.CustomerRef = customerId;
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        Assert.Equal(customerId, bill.CustomerRef);
        var stored = await fixture.Service.GetById(bill.BillId, default);
        Assert.Equal(customerId, stored.CustomerRef);
    }

    [Fact]
    public async Task AssignCustomerUpdatesUnpaidBillAndRejectsPaidBill()
    {
        await using var fixture = await BillFixture.Create();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        Assert.Null(bill.CustomerRef);

        var customerId = fixture.Customers.CustomerId;
        var updated = await fixture.Service.AssignCustomer(bill.BillId, null, "0901234567", default);
        Assert.Equal(customerId, updated.CustomerRef);
        Assert.Equal((bill.RestaurantId, (Guid?)null, "0901234567"), Assert.Single(fixture.Customers.Requests));

        var stored = await fixture.Service.GetById(bill.BillId, default);
        Assert.Equal(customerId, stored.CustomerRef);

        var dbBill = await fixture.Db.Bills.FindAsync(bill.BillId);
        dbBill!.Status = "Paid";
        await fixture.Db.SaveChangesAsync();

        await Status(409, () => fixture.Service.AssignCustomer(bill.BillId, Guid.NewGuid(), null, default));
        Assert.Single(fixture.Customers.Requests);
    }

    [Fact]
    public async Task AssignCustomerChecksRestaurantAndCashierBeforeCustomerLookup()
    {
        await using var fixture = await BillFixture.Create();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        var actorId = fixture.Actor.Scope.UserId;
        fixture.Actor.Scope = new BillingAccessScope
        {
            UserId = actorId,
            RoleId = "cashier",
            RestaurantIds = [Guid.NewGuid()]
        };
        await Status(403, () => fixture.Service.AssignCustomer(bill.BillId, null, "0901234567", default));

        fixture.Actor.Scope = new BillingAccessScope
        {
            UserId = actorId,
            RoleId = "manager",
            RestaurantIds = [bill.RestaurantId]
        };
        await Status(403, () => fixture.Service.AssignCustomer(bill.BillId, null, "0901234567", default));
        Assert.Empty(fixture.Customers.Requests);
        Assert.Null((await fixture.Db.Bills.AsNoTracking().SingleAsync()).CustomerRef);
    }

    [Fact]
    public async Task Create_WithCustomerRefHavingTierDiscount_AutoAppliesTierDiscount()
    {
        await using var fixture = await BillFixture.Create();
        var customerId = fixture.Customers.CustomerId;
        fixture.Source.Value.CustomerRef = customerId;
        fixture.Customers.Profile = new BillingLoyaltyCustomerDTO
        {
            CustomerId = customerId,
            NormalizedPhone = "0901234567",
            CustomerName = "Khách Vàng",
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = "GOLD",
            LoyaltyTierName = "Hạng Vàng",
            DiscountPercent = 10m,
            AvailablePoints = 50,
            MoneyPerRedeemedPoint = 100m
        };

        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        Assert.Equal(20.13m, bill.DiscountAmount);
        var tierAdj = Assert.Single(bill.Adjustments);
        Assert.Equal(BillService.TierAdjustmentType, tierAdj.Type);
        Assert.Equal(20.13m, tierAdj.Amount);
        Assert.True(bill.TotalAmount < 232m);
    }

    [Fact]
    public async Task AssignCustomer_AutoAppliesTierDiscount_AndAllowsRemoveAndReapply()
    {
        await using var fixture = await BillFixture.Create();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        var customerId = fixture.Customers.CustomerId;
        fixture.Customers.Profile = new BillingLoyaltyCustomerDTO
        {
            CustomerId = customerId,
            NormalizedPhone = "0901234567",
            CustomerName = "Khách Bạc",
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = "SILVER",
            LoyaltyTierName = "Hạng Bạc",
            DiscountPercent = 10m,
            AvailablePoints = 20,
            MoneyPerRedeemedPoint = 100m
        };

        var assigned = await fixture.Service.AssignCustomer(bill.BillId, null, "0901234567", default);
        Assert.Equal(20.13m, assigned.DiscountAmount);
        Assert.Single(assigned.Adjustments, a => a.Type == BillService.TierAdjustmentType);

        var removed = await fixture.Service.RemoveTierDiscount(bill.BillId, default);
        Assert.Equal(0m, removed.DiscountAmount);
        Assert.Empty(removed.Adjustments);

        var reapplied = await fixture.Service.ApplyTierDiscount(bill.BillId, default);
        Assert.Equal(20.13m, reapplied.DiscountAmount);
        Assert.Single(reapplied.Adjustments, a => a.Type == BillService.TierAdjustmentType);
    }

    [Fact]
    public async Task RedeemPoints_StacksWithTierDiscount_AndRemoveCancelsReservation()
    {
        await using var fixture = await BillFixture.Create();
        fixture.Source.Value.Items[0].Item.BaseUnitPrice = 10000m;
        fixture.Source.Value.Items[0].Item.Options.Clear();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        var customerId = fixture.Customers.CustomerId;
        fixture.Customers.Profile = new BillingLoyaltyCustomerDTO
        {
            CustomerId = customerId,
            NormalizedPhone = "0901234567",
            CustomerName = "Khách Vàng",
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = "GOLD",
            LoyaltyTierName = "Hạng Vàng",
            DiscountPercent = 10m,
            AvailablePoints = 50,
            MoneyPerRedeemedPoint = 100m
        };

        var withTier = await fixture.Service.AssignCustomer(bill.BillId, null, "0901234567", default);
        Assert.Equal(1000m, withTier.DiscountAmount);

        var withPoints = await fixture.Service.RedeemPoints(bill.BillId, 20, default);
        Assert.Equal(3000m, withPoints.DiscountAmount);
        Assert.Equal(2, withPoints.Adjustments.Count);
        Assert.Contains(withPoints.Adjustments, a => a.Type == BillService.TierAdjustmentType && a.Amount == 1000m);
        Assert.Contains(withPoints.Adjustments, a => a.Type == BillService.PointsAdjustmentType && a.Amount == 2000m);

        var afterCancel = await fixture.Service.RemoveRedeemedPoints(bill.BillId, default);
        Assert.Equal(1000m, afterCancel.DiscountAmount);
        Assert.Single(afterCancel.Adjustments, a => a.Type == BillService.TierAdjustmentType);
        Assert.Single(fixture.Customers.Cancellations);
    }

    [Fact]
    public async Task RedeemPoints_ExceedingRemainingSubTotal_CancelsReservationAndThrows400()
    {
        await using var fixture = await BillFixture.Create();
        fixture.Source.Value.Items[0].Item.BaseUnitPrice = 1000m;
        fixture.Source.Value.Items[0].Item.Options.Clear();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        fixture.Customers.Profile = new BillingLoyaltyCustomerDTO
        {
            CustomerId = fixture.Customers.CustomerId,
            NormalizedPhone = "0901234567",
            CustomerName = "Khách",
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = "BRONZE",
            LoyaltyTierName = "Hạng Đồng",
            DiscountPercent = 0m,
            AvailablePoints = 100,
            MoneyPerRedeemedPoint = 100m
        };
        await fixture.Service.AssignCustomer(bill.BillId, null, "0901234567", default);

        await Status(400, () => fixture.Service.RedeemPoints(bill.BillId, 20, default));
        Assert.Single(fixture.Customers.Cancellations);
        var stored = await fixture.Service.GetById(bill.BillId, default);
        Assert.Equal(0m, stored.DiscountAmount);
        Assert.Empty(stored.Adjustments);
    }

    [Fact]
    public async Task AssignCustomer_SwitchingToDifferentCustomer_CancelsOldPointReservation()
    {
        await using var fixture = await BillFixture.Create();
        fixture.Source.Value.Items[0].Item.BaseUnitPrice = 10000m;
        fixture.Source.Value.Items[0].Item.Options.Clear();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        var firstCustomer = fixture.Customers.CustomerId;
        fixture.Customers.Profile = new BillingLoyaltyCustomerDTO
        {
            CustomerId = firstCustomer,
            NormalizedPhone = "0901234567",
            CustomerName = "Khách 1",
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = "BRONZE",
            LoyaltyTierName = "Hạng Đồng",
            DiscountPercent = 0m,
            AvailablePoints = 50,
            MoneyPerRedeemedPoint = 100m
        };
        await fixture.Service.AssignCustomer(bill.BillId, null, "0901234567", default);
        await fixture.Service.RedeemPoints(bill.BillId, 10, default);

        var secondCustomer = Guid.NewGuid();
        fixture.Customers.NextCustomerId = secondCustomer;
        fixture.Customers.Profile = new BillingLoyaltyCustomerDTO
        {
            CustomerId = secondCustomer,
            NormalizedPhone = "0909999999",
            CustomerName = "Khách 2",
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = "GOLD",
            LoyaltyTierName = "Hạng Vàng",
            DiscountPercent = 10m,
            AvailablePoints = 0,
            MoneyPerRedeemedPoint = 100m
        };

        var switched = await fixture.Service.AssignCustomer(bill.BillId, null, "0909999999", default);
        Assert.Equal(secondCustomer, switched.CustomerRef);
        Assert.Single(fixture.Customers.Cancellations);
        Assert.Equal(1000m, switched.DiscountAmount);
        Assert.Single(switched.Adjustments, a => a.Type == BillService.TierAdjustmentType);
    }

    [Fact]
    public async Task CookingAndServingProgressDoesNotInvalidateFinancialSnapshot()
    {
        await using var fixture = await BillFixture.Create();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        fixture.Source.Value.Items[0].Item.Status = "Served";
        Assert.Equal("Current", (await fixture.Service.GetById(bill.BillId, default)).SourceStatus);
        fixture.Source.Value.PendingOrderCount = 1;
        Assert.Equal("Stale", (await fixture.Service.GetById(bill.BillId, default)).SourceStatus);
    }

    [Fact]
    public async Task CreationPersistsActualCostSeparatelyFromTheAmountCharged()
    {
        await using var fixture = await BillFixture.Create();
        Assert.Single(fixture.Source.Value.Items).CogsSnapshot = 52500m;
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        Assert.True(bill.HasCompleteCogs);
        Assert.Equal(52500m, Assert.Single(bill.Items).CogsSnapshot);
        Assert.Equal(52500m, (await fixture.Db.BillLines.SingleAsync()).CogsSnapshot);
        Assert.Equal(232m, bill.TotalAmount);
    }

    [Fact]
    public async Task CreationUsesOrderSnapshotsStoresUnknownCogsAndRoundsVndTotal()
    {
        await using var fixture = await BillFixture.Create();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        Assert.Equal(201.25m, bill.SubTotal);
        Assert.Equal(10.06m, bill.ServiceAmount);
        Assert.Equal(21.13m, bill.VatAmount);
        Assert.Equal(232m, bill.TotalAmount);
        Assert.Equal(-0.44m, bill.RoundingAdjustment);
        Assert.False(bill.HasCompleteCogs);
        Assert.Null(Assert.Single(bill.Items).CogsSnapshot);
        Assert.Equal("Unpaid", bill.Status);
        Assert.Equal("MatchedAtCreation", bill.SourceStatus);
        Assert.Contains(bill.Warnings, warning => warning.Contains("chưa được phục vụ"));
        Assert.Equal((double)bill.ServiceAmount, await fixture.Db.BillLines.SumAsync(line => (double)line.ServiceAllocated), 2);
        Assert.Empty(await fixture.Db.Payments.ToListAsync());
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("manager", false)]
    [InlineData("waiter", false)]
    [InlineData("kitchen", false)]
    public async Task OtherRolesCannotCreate(string role, bool administrator)
    {
        await using var fixture = await BillFixture.Create();
        fixture.Actor.Scope.RoleId = role;
        fixture.Actor.Scope.IsAdministrator = administrator;
        await Status(403, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
        Assert.Empty(await fixture.Db.Bills.ToListAsync());
        Assert.Equal(0, fixture.Source.Calls);
    }

    [Fact]
    public async Task CrossBranchAndRevokedAssignmentsCannotCreateOrRead()
    {
        await using var fixture = await BillFixture.Create();
        var result = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        fixture.Actor.Scope.RestaurantIds = [Guid.NewGuid()];
        await Status(403, () => fixture.Service.GetById(result.BillId, default));
        await Status(403, () => fixture.Service.GetAll(new BillQueryDTO
        {
            RestaurantId = result.RestaurantId
        }, default));
        fixture.Source.Value.TableSessionId = Guid.NewGuid();
        await Status(403, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
        Assert.Single(await fixture.Db.Bills.ToListAsync());
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("manager", false)]
    [InlineData("cashier", false)]
    public async Task ReadScopeMatchesRegisters(string role, bool administrator)
    {
        await using var fixture = await BillFixture.Create();
        var created = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        fixture.Actor.Scope.RoleId = role;
        fixture.Actor.Scope.IsAdministrator = administrator;
        var read = await fixture.Service.GetById(created.BillId, default);
        Assert.Equal("Current", read.SourceStatus);
        Assert.Single((await fixture.Service.GetAll(new BillQueryDTO(), default)).Items);
    }

    [Fact]
    public async Task MissingFutureOrAmbiguousPolicyCannotCreateBills()
    {
        await using var fixture = await BillFixture.Create();
        fixture.Db.TaxFeePolicies.RemoveRange(fixture.Db.TaxFeePolicies);
        await fixture.Db.SaveChangesAsync();
        await Status(409, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
        Assert.Empty(await fixture.Db.Bills.ToListAsync());
        fixture.Db.TaxFeePolicies.Add(Policy(DateTime.UtcNow.AddDays(1)));
        await fixture.Db.SaveChangesAsync();
        await Status(409, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
    }

    [Fact]
    public async Task DisabledServiceFeeDoesNotChargeItsConfiguredRate()
    {
        await using var fixture = await BillFixture.Create();
        var policy = await fixture.Db.TaxFeePolicies.SingleAsync();
        policy.ServiceEnabled = false;
        await fixture.Db.SaveChangesAsync();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        Assert.Equal(0, bill.ServiceAmount);
        Assert.Equal(0, bill.ServiceRateSnapshot);
        Assert.Equal(221, bill.TotalAmount);
    }

    [Fact]
    public async Task RepeatCreationDoesNotChargeItemsTwice()
    {
        await using var fixture = await BillFixture.Create();
        await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        await Status(409, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
        Assert.Single(await fixture.Db.Bills.ToListAsync());
        Assert.Single(await fixture.Db.BillLines.ToListAsync());
    }

    [Fact]
    public async Task ChangedOrdersMarkBillStaleWithoutOverwritingAmounts()
    {
        await using var fixture = await BillFixture.Create();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        fixture.Source.Value.Items[0].Quantity++;
        var read = await fixture.Service.GetById(bill.BillId, default);
        Assert.Equal("Stale", read.SourceStatus);
        Assert.Equal(bill.TotalAmount, read.TotalAmount);
        Assert.Equal(bill.Items[0].Quantity, read.Items[0].Quantity);
        var policy = await fixture.Db.TaxFeePolicies.SingleAsync();
        policy.VatRate = 0.2m;
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(bill.VatRateSnapshot, (await fixture.Service.GetById(bill.BillId, default)).VatRateSnapshot);
    }

    [Fact]
    public async Task ChangedSnapshotDuringCreationRollsBack()
    {
        await using var fixture = await BillFixture.Create();
        fixture.Source.ChangeOnSecondRead = true;
        await Status(409, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
        Assert.Empty(await fixture.Db.Bills.ToListAsync());
        Assert.Empty(await fixture.Db.BillLines.ToListAsync());
    }

    [Fact]
    public async Task PendingAndEmptySessionsCannotProduceIncompleteBills()
    {
        await using var fixture = await BillFixture.Create();
        fixture.Source.Value.PendingOrderCount = 1;
        await Status(409, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
        fixture.Source.Value.PendingOrderCount = 0;
        fixture.Source.Value.Items.Clear();
        await Status(409, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
    }

    [Fact]
    public async Task MissingOriginalTableOrDuplicateSourceIdsAreNotInvented()
    {
        await using var fixture = await BillFixture.Create();
        var line = fixture.Source.Value.Items[0];
        line.OriginalTableId = Guid.Empty;
        await Status(503, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
        line.OriginalTableId = Guid.NewGuid();
        fixture.Source.Value.Items.Add(line);
        await Status(503, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
    }

    [Fact]
    public async Task PriceBasisMustBeExplicit()
    {
        await using var fixture = await BillFixture.Create();
        fixture.Settings.OrderPriceBasis = string.Empty;
        await Status(409, () => fixture.Service.Create(fixture.Source.Value.TableSessionId, default));
    }

    [Theory]
    [InlineData(503)]
    [InlineData(409)]
    [InlineData(404)]
    public async Task UnavailableSourceRetainsBillWithoutClaimingItIsCurrent(int status)
    {
        await using var fixture = await BillFixture.Create();
        var bill = await fixture.Service.Create(fixture.Source.Value.TableSessionId, default);
        fixture.Source.Error = new BillingException(status, "Source unavailable.");
        var read = await fixture.Service.GetById(bill.BillId, default);
        Assert.Equal("Unavailable", read.SourceStatus);
        Assert.Equal(bill.TotalAmount, read.TotalAmount);
        Assert.Contains(read.Warnings, warning => warning.Contains("tính cập nhật"));
    }

    private static TaxFeePolicy Policy(DateTime effective)
    {
        return new TaxFeePolicy
        {
            TaxFeePolicyId = Guid.NewGuid(),
            Version = 1,
            VatRate = 0.1m,
            ServiceRate = 0.05m,
            ServiceEnabled = true,
            EffectiveFrom = effective
        };
    }

    private static async Task Status(int expected, Func<Task> action)
    {
        Assert.Equal(expected, (await Assert.ThrowsAsync<BillingException>(action)).StatusCode);
    }

    internal sealed class BillFixture : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        public BillTestDb Db { get; }
        public ShiftIdentity Actor { get; } = new();
        public BillSource Source { get; } = new();
        public BillSettings Settings { get; } = new()
        {
            Currency = "VND",
            OrderPriceBasis = "Exclusive"
        };
        public BillService Service { get; }
        public BillCustomerClient Customers { get; } = new();

        private BillFixture(SqliteConnection connection)
        {
            this.connection = connection;
            Db = new BillTestDb(new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(connection).Options);
            Actor.Scope = new BillingAccessScope
            {
                UserId = Guid.NewGuid(),
                RoleId = "cashier",
                RestaurantIds = [Source.Value.RestaurantId]
            };
            Service = new BillService(new BillRepository(Db), new TaxFeePolicyRepository(Db), new UnitOfWork<BillingDbContext>(Db),
                Actor, Source, Options.Create(new CashRegisterAccessSettings
                {
                    CashierRoleIds = ["cashier"],
                    ManagerRoleIds = ["manager"]
                }), Options.Create(Settings), TimeProvider.System, Customers, new BillAdjustmentRepository(Db));
        }

        public static async Task<BillFixture> Create()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var fixture = new BillFixture(connection);
            await fixture.Db.Database.EnsureCreatedAsync();
            fixture.Db.TaxFeePolicies.Add(Policy(DateTime.UtcNow.AddDays(-1)));
            await fixture.Db.SaveChangesAsync();
            return fixture;
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    internal sealed class BillCustomerClient : ICustomerLoyaltyClient
    {
        public Guid CustomerId { get; } = Guid.NewGuid();
        public Guid? NextCustomerId { get; set; }
        public BillingLoyaltyCustomerDTO? Profile { get; set; }
        public Func<Guid, Guid, int, BillingPointReservationDTO>? OnReserve { get; set; }
        public List<(Guid RestaurantId, Guid? CustomerId, string? PhoneNumber)> Requests { get; } = [];
        public List<(Guid RestaurantId, Guid BillId)> Cancellations { get; } = [];
        public Action? OnCancel { get; set; }

        public Task<Guid> ResolveForBillAsync(Guid restaurantId, Guid? customerId, string? phoneNumber, CancellationToken ct)
        {
            Requests.Add((restaurantId, customerId, phoneNumber));
            return Task.FromResult(NextCustomerId ?? CustomerId);
        }

        public Task<BillingLoyaltyCustomerDTO?> GetCustomerAsync(Guid restaurantId, Guid customerId, CancellationToken ct)
        {
            if (Profile is not null && Profile.CustomerId == customerId)
            {
                return Task.FromResult<BillingLoyaltyCustomerDTO?>(Profile);
            }

            return Task.FromResult<BillingLoyaltyCustomerDTO?>(null);
        }

        public Task<BillingPointReservationDTO> ReservePointsAsync(Guid restaurantId, Guid customerId, Guid billId, int points, CancellationToken ct)
        {
            if (OnReserve is not null)
            {
                return Task.FromResult(OnReserve(customerId, billId, points));
            }

            return Task.FromResult(new BillingPointReservationDTO
            {
                PointReservationId = Guid.NewGuid(),
                ReservedPoints = points,
                DiscountAmount = points * 100m,
                RemainingPoints = 0
            });
        }

        public Task CancelPointsAsync(Guid restaurantId, Guid billId, CancellationToken ct)
        {
            Cancellations.Add((restaurantId, billId));
            OnCancel?.Invoke();
            return Task.CompletedTask;
        }

        public Task EarnPointsAsync(Guid restaurantId, Guid customerId, Guid billId, decimal finalAmount, CancellationToken ct)
        {
            throw new NotSupportedException();
        }

        public Task CommitPointsAsync(Guid restaurantId, Guid billId, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
    }

    internal sealed class BillTestDb(DbContextOptions<BillingDbContext> options) : BillingDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Bill>().Property(bill => bill.Version).HasDefaultValueSql("X'0000000000000000'");
        }
    }

    internal sealed class BillSource : IBillSourceClient
    {
        public int Calls { get; private set; }
        public bool ChangeOnSecondRead { get; set; }
        public int? ChangeOnCall { get; set; }
        public BillingException? Error { get; set; }
        public BillSourceDTO Value { get; } = new()
        {
            TableSessionId = Guid.NewGuid(),
            RestaurantId = Guid.NewGuid(),
            Items =
            [
                new BillSourceLineDTO
                {
                    OrderItemId = Guid.NewGuid(),
                    OriginalTableId = Guid.NewGuid(),
                    Quantity = 1,
                    Item = new BillItemSnapshot
                    {
                        OrderId = Guid.NewGuid(),
                        ItemId = Guid.NewGuid(),
                        Name = "Test dish",
                        BaseUnitPrice = 200.25m,
                        Status = "Ready",
                        Options =
                        [
                            new BillOptionSnapshot
                            {
                                OptionId = Guid.NewGuid(),
                                Name = "Extra",
                                ExtraPrice = 1,
                                Quantity = 1
                            }
                        ]
                    }
                }
            ]
        };

        public Task<BillSourceDTO> GetBySessionAsync(Guid sessionId, CancellationToken ct)
        {
            Calls++;
            if (Error is not null)
            {
                throw Error;
            }

            if ((ChangeOnSecondRead && Calls == 2) || Calls == ChangeOnCall)
            {
                Value.Items[0].Quantity++;
            }

            return Task.FromResult(Value);
        }
    }
}

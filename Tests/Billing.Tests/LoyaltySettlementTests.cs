using Billing.BLL.Implements;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.DAL.Implements;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Billing.Tests;

public sealed class LoyaltySettlementTests
{
    [Fact]
    public async Task OutboxWriteFailureRollsBackTheCashSettlement()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create(withHandover: true);
        var bill = await fixture.Db.Bills.SingleAsync();
        bill.CustomerRef = Guid.NewGuid();
        await fixture.Db.SaveChangesAsync();
        await fixture.Db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_loyalty_insert BEFORE INSERT ON LoyaltySettlementOutbox BEGIN SELECT RAISE(ABORT, 'isolated-write-failure'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.Pay(300));
        Assert.Equal("Unpaid", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(0, await fixture.Db.Payments.AsNoTracking().CountAsync(value => value.Status == "Paid"));
        Assert.Empty(await fixture.Db.LoyaltySettlements.AsNoTracking().ToListAsync());
        Assert.Empty(await fixture.Db.CashMovements.AsNoTracking().Where(value => value.Type == "Sale").ToListAsync());
    }

    [Fact]
    public async Task PayOsSettlementAndReplayQueueOnlyOneBillEvent()
    {
        await using var fixture = await PayOsPaymentServiceTests.Fixture.Create();
        var bill = await fixture.Core.Db.Bills.SingleAsync();
        bill.CustomerRef = Guid.NewGuid();
        await fixture.Core.Db.SaveChangesAsync();
        var first = await fixture.CreatePayment();
        Assert.Empty(await fixture.Core.Db.LoyaltySettlements.ToListAsync());
        fixture.Provider.Settle(232);
        await fixture.Service.Reconcile(first.Payment.PaymentId, default);
        await fixture.Service.Reconcile(first.Payment.PaymentId, default);
        var queued = Assert.Single(await fixture.Core.Db.LoyaltySettlements.ToListAsync());
        Assert.Equal(bill.CustomerRef, queued.CustomerId);
        Assert.Equal(232, queued.EligibleAmount);
    }

    [Fact]
    public async Task CollectionSettlementQueuesTheOriginalBillOnce()
    {
        await using var fixture = await CollectionPaymentTests.Create();
        var bill = await fixture.Db.Bills.SingleAsync();
        bill.CustomerRef = Guid.NewGuid();
        await fixture.Db.SaveChangesAsync();
        var service = CollectionPaymentTests.Make(fixture, new PayOsPaymentServiceTests.FakeProvider());
        var draft = await CollectionPaymentTests.Draft(fixture);
        var key = Guid.NewGuid().ToString();
        var request = new CollectionPaymentRequest
        {
            CashShiftId = fixture.ShiftId,
            CashReceived = 300
        };
        await service.PayCash(fixture.Bill.RestaurantId, draft.PaymentCollectionId, key, request, default);
        await service.PayCash(fixture.Bill.RestaurantId, draft.PaymentCollectionId, key, request, default);
        var queued = Assert.Single(await fixture.Db.LoyaltySettlements.ToListAsync());
        Assert.Equal(bill.BillId, queued.BillId);
        Assert.Equal(bill.CustomerRef, queued.CustomerId);
    }

    [Fact]
    public async Task RealCashSettlementQueuesOnceAndCanRecoverAfterCustomerOutage()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create(withHandover: true);
        var bill = await fixture.Db.Bills.SingleAsync();
        bill.CustomerRef = Guid.NewGuid();
        await fixture.Db.SaveChangesAsync();
        Assert.Empty(await fixture.Db.LoyaltySettlements.ToListAsync());
        await fixture.Pay(300);
        var queued = Assert.Single(await fixture.Db.LoyaltySettlements.AsNoTracking().ToListAsync());
        Assert.Equal(bill.CustomerRef, queued.CustomerId);
        Assert.Equal(bill.RestaurantId, queued.RestaurantId);
        Assert.Equal(bill.TotalAmount, queued.EligibleAmount);
        var clock = new Clock(DateTime.UtcNow.AddMinutes(1));
        var remote = new Remote();
        var repository = new LoyaltySettlementRepository(fixture.Db);
        var service = new LoyaltySettlementService(repository, remote, clock, NullLogger<LoyaltySettlementService>.Instance);
        await service.ProcessPending(default);
        var failed = await fixture.Db.LoyaltySettlements.AsNoTracking().SingleAsync();
        Assert.Null(failed.CompletedAt);
        Assert.Equal(1, failed.Attempts);
        Assert.NotNull(failed.LastErrorCode);
        Assert.Equal("Paid", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        remote.Unavailable = false;
        clock.Now = failed.NextAttemptAt.AddSeconds(1);
        // A new service instance simulates a restarted worker with only persisted state.
        await new LoyaltySettlementService(repository, remote, clock, NullLogger<LoyaltySettlementService>.Instance).ProcessPending(default);
        var finished = await fixture.Db.LoyaltySettlements.AsNoTracking().SingleAsync();
        Assert.NotNull(finished.CompletedAt);
        Assert.Equal(2, finished.Attempts);
        Assert.Null(finished.LastErrorCode);
        Assert.Equal(1, remote.Successes);
        await service.ProcessPending(default);
        Assert.Equal(1, remote.Successes);
        Assert.Equal(2, remote.Calls);
    }

    [Fact]
    public async Task FailedOrUnlinkedPaymentDoesNotQueueAndInsertedPaidHistoryIsNotBackfilled()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create(withHandover: true);
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Pay(1));
        Assert.Empty(await fixture.Db.LoyaltySettlements.ToListAsync());
        await fixture.Pay(300);
        Assert.Empty(await fixture.Db.LoyaltySettlements.ToListAsync());
        fixture.Db.Bills.Add(new Bill
        {
            BillId = Guid.NewGuid(),
            RestaurantId = fixture.Bill.RestaurantId,
            BillNumber = "Historical-paid",
            Status = "Paid",
            Currency = "VND",
            CustomerRef = Guid.NewGuid(),
            TotalAmount = 100,
            PaidAt = DateTime.UtcNow
        });
        await fixture.Db.SaveChangesAsync();
        Assert.Empty(await fixture.Db.LoyaltySettlements.ToListAsync());
    }

    [Fact]
    public async Task LeaseHasOneOwnerAndExpiredOwnerCannotCompleteTheNewClaim()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create(withHandover: true);
        var bill = await fixture.Db.Bills.SingleAsync();
        bill.CustomerRef = Guid.NewGuid();
        await fixture.Db.SaveChangesAsync();
        await fixture.Pay(300);
        var repository = new LoyaltySettlementRepository(fixture.Db);
        var now = DateTime.UtcNow.AddMinutes(1);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Assert.True(await repository.TryClaimAsync(bill.BillId, first, now, default));
        Assert.False(await repository.TryClaimAsync(bill.BillId, second, now, default));
        Assert.True(await repository.TryClaimAsync(bill.BillId, second, now.AddMinutes(3), default));
        await repository.FinishAsync(bill.BillId, first, now.AddMinutes(3), now.AddMinutes(4), null, default);
        Assert.Null((await fixture.Db.LoyaltySettlements.AsNoTracking().SingleAsync()).CompletedAt);
        await repository.FinishAsync(bill.BillId, second, now.AddMinutes(3), now.AddMinutes(4), null, default);
        Assert.NotNull((await fixture.Db.LoyaltySettlements.AsNoTracking().SingleAsync()).CompletedAt);
    }

    private sealed class Clock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow()
        {
            return new DateTimeOffset(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
        }
    }

    private sealed class Remote : ICustomerLoyaltyClient
    {
        public bool Unavailable { get; set; } = true;
        public int Calls { get; private set; }
        public int Successes { get; private set; }

        public Task CompleteSettlementAsync(Guid restaurant, Guid customer, Guid bill, decimal amount, CancellationToken ct)
        {
            Calls++;
            if (Unavailable)
            {
                throw new InvalidOperationException("Isolated dependency outage");
            }

            Successes++;
            return Task.CompletedTask;
        }

        public Task<Guid> ResolveForBillAsync(Guid restaurant, Guid? customer, string? phone, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
        public Task<BillingLoyaltyCustomerDTO?> GetCustomerAsync(Guid restaurant, Guid customer, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
        public Task<BillingPointReservationDTO> ReservePointsAsync(Guid restaurant, Guid customer, Guid bill, int points, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
        public Task CancelPointsAsync(Guid restaurant, Guid bill, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
        public Task EarnPointsAsync(Guid restaurant, Guid customer, Guid bill, decimal amount, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
        public Task CommitPointsAsync(Guid restaurant, Guid bill, CancellationToken ct)
        {
            throw new NotSupportedException();
        }
    }
}

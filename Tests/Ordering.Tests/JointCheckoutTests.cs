using Microsoft.EntityFrameworkCore;
using Ordering.BLL.Implements;
using Ordering.BLL.Interfaces;
using Ordering.Common.Exceptions;
using Ordering.DAL.Implements;
using Ordering.DAL.Models;
using Shared.Common.Billing;
using Xunit;
using Shared.Persistence.UnitOfWorks;

namespace Ordering.Tests;

public sealed class JointCheckoutTests
{
    [Fact]
    public async Task InvalidSecondSnapshotRollsBackTheFirstSessionLock()
    {
        using var f = new OrderingFlowTests.Fixture();
        var command = Command(f);
        command.Members[1] = command.Members[1] with { SourceHash = new string('f', 64) };
        await Assert.ThrowsAsync<OrderingException>(() => Service(f).Execute(command, "Freeze", default));
        f.Db.ChangeTracker.Clear();
        Assert.Empty(await f.Db.CheckoutLocks.ToListAsync());
    }

    [Fact]
    public async Task ConflictingSecondCheckoutNeverFreezesOnlyTheFirstSession()
    {
        using var f = new OrderingFlowTests.Fixture();
        var command = Command(f);
        f.Db.CheckoutLocks.Add(new CheckoutLock
        {
            CheckoutId = Guid.NewGuid(),
            TableSessionRef = command.Members[1].TableSessionId,
            Status = "Frozen",
            SourceHash = CheckoutHash.Compute([]),
            CreatedAt = DateTime.UtcNow
        });
        await f.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<OrderingException>(() => Service(f).Execute(command, "Freeze", default));
        f.Db.ChangeTracker.Clear();
        Assert.Single(await f.Db.CheckoutLocks.ToListAsync());
    }

    [Fact]
    public async Task AtomicBindAndReleaseAreRetryableAndLateReleaseCannotUnlockNewGroup()
    {
        using var f = new OrderingFlowTests.Fixture();
        var command = Command(f);
        var service = Service(f);
        await service.Execute(command, "Freeze", default);
        await service.Execute(command, "Freeze", default);
        command.BillId = Guid.NewGuid();
        await service.Execute(command, "Bind", default);
        Assert.All(await f.Db.CheckoutLocks.ToListAsync(), value => Assert.Equal(command.BillId, value.BillIdRef));
        await service.Execute(command, "Release", default);
        var next = Command(f);
        next.Members = command.Members.Select(value => value with { CheckoutId = Guid.NewGuid() }).ToList();
        await service.Execute(next, "Freeze", default);
        await service.Execute(command, "Release", default);
        Assert.Equal(2, await f.Db.CheckoutLocks.CountAsync(value => value.ReleasedAt == null));
        await Assert.ThrowsAsync<OrderingException>(() => service.Execute(command, "Freeze", default));
    }

    [Fact]
    public async Task CrossRestaurantSessionIsRejectedBeforeAnyLockIsPersisted()
    {
        using var f = new OrderingFlowTests.Fixture();
        var command = Command(f);
        command.RestaurantId = Guid.NewGuid();
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderingException>(() =>
            Service(f).Execute(command, "Freeze", default))).StatusCode);
        Assert.Empty(await f.Db.CheckoutLocks.ToListAsync());
    }

    private static JointCheckoutCommand Command(OrderingFlowTests.Fixture f)
    {
        return new JointCheckoutCommand
        {
            JointBillId = Guid.NewGuid(),
            RestaurantId = f.Restaurant,
            Members =
            [
                new JointCheckoutMember(f.Session, Guid.NewGuid(), CheckoutHash.Compute([])),
                new JointCheckoutMember(Guid.NewGuid(), Guid.NewGuid(), CheckoutHash.Compute([]))
            ]
        };
    }

    private static JointCheckoutService Service(OrderingFlowTests.Fixture f)
    {
        return new JointCheckoutService(new CheckoutLockRepository(f.Db), new OrderRepository(f.Db),
            new OrderingTransaction(new UnitOfWork<OrderingDbContext>(f.Db)), new Access(),
            new Sessions(f.Restaurant), new ReleaseAccess(), TimeProvider.System);
    }

    private sealed class Access : ICheckoutAccess
    {
        public Task RequireAsync(Guid sessionId, string guestToken, bool write, CancellationToken ct)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class Sessions(Guid restaurantId) : IBillingSessionClient
    {
        public Task<Guid> GetRestaurantIdAsync(Guid sessionId, CancellationToken ct)
        {
            return Task.FromResult(restaurantId);
        }
    }

    private sealed class ReleaseAccess : ICheckoutReleaseAuthorization
    {
        public Task RequireAsync(Guid sessionId, Guid checkoutId, CancellationToken ct)
        {
            return Task.CompletedTask;
        }
    }
}

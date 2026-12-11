using Microsoft.EntityFrameworkCore;
using Ordering.BLL.Implements;
using Ordering.BLL.Interfaces;
using Ordering.Common.Exceptions;
using Ordering.DAL.Implements;
using Ordering.DAL.Models;
using Shared.Common.Billing;
using Shared.Persistence.UnitOfWorks;
using Xunit;

namespace Ordering.Tests;

public sealed class UnusedReturnCheckoutTests
{
    [Fact]
    public async Task FreezeBindAndRelease_CommitsReturnRestocksAndReversesCleanly()
    {
        using var f = new OrderingFlowTests.Fixture();
        var (orderId, orderItemId, taskId, hash) = await SeedServedCocaOrder(f, quantity: 10);

        var inventory = new FakeInventoryReturns { RestockResult = true, ReverseResult = true };
        var orderRepo = new OrderRepository(f.Db);
        var returnRepo = new OrderItemReturnRepository(f.Db);
        var billingOrders = new BillingOrderService(orderRepo, new Sessions(f.Restaurant), new AllowOrderReportAccess(), returnRepo);
        var checkout = CreateCheckoutService(f, inventory);

        // Pre-checkout snapshot reports returnable and pending cancellation
        var initial = await billingOrders.GetBySession(f.Session, default);
        var line = Assert.Single(initial.Items);
        Assert.True(line.IsReturnable);
        Assert.Equal(10, line.Quantity);
        Assert.Equal(0, line.PendingCancellationQuantity);

        var jointBillId = Guid.NewGuid();
        var checkoutId = jointBillId;
        var command = new JointCheckoutCommand
        {
            JointBillId = jointBillId,
            RestaurantId = f.Restaurant,
            Members = [new JointCheckoutMember(f.Session, checkoutId, hash)],
            Returns = [new JointCheckoutReturnItem(orderItemId, 2, "Khach khong dung het")]
        };

        // Freeze commits return and calls inventory restock
        await checkout.Execute(command, "Freeze", default);
        Assert.Equal(1, inventory.RestockCalls);
        var restockReq = Assert.Single(inventory.LastRestockItems);
        Assert.Equal(taskId, restockReq.TaskId);
        Assert.Equal(10, restockReq.OriginalTaskQuantity);
        Assert.Equal(2, restockReq.ReturnQuantity);

        // Idempotent retry on Freeze does not duplicate OrderItemReturn or re-call Inventory
        await checkout.Execute(command, "Freeze", default);
        Assert.Equal(1, inventory.RestockCalls);
        var storedReturn = await f.Db.OrderItemReturns.SingleAsync();
        Assert.Equal("Committed", storedReturn.Status);
        Assert.True(storedReturn.InventoryRestocked);
        Assert.Equal(2, storedReturn.Quantity);

        // BillingOrderService with jointBillId restores pre-return Qty=10 + CommittedReturnQuantity=2 while keeping post-return COGS
        var forCompleteCreation = await billingOrders.GetBySession(f.Session, jointBillId, default);
        var completeLine = Assert.Single(forCompleteCreation.Items);
        Assert.Equal(10, completeLine.Quantity);
        Assert.Equal(2, completeLine.CommittedReturnQuantity);
        Assert.Equal(80000m, completeLine.CogsSnapshot);

        // Ordering state is post-return (8 remaining, COGS = 80000)
        var afterFreeze = await billingOrders.GetBySession(f.Session, default);
        var afterLine = Assert.Single(afterFreeze.Items);
        Assert.Equal(8, afterLine.Quantity);

        // Bind uses post-return hash
        var lockRow = await f.Db.CheckoutLocks.SingleAsync();
        var bindCommand = new JointCheckoutCommand
        {
            JointBillId = jointBillId,
            RestaurantId = f.Restaurant,
            BillId = jointBillId,
            Members = [new JointCheckoutMember(f.Session, checkoutId, lockRow.SourceHash)],
            Returns = command.Returns
        };
        await checkout.Execute(bindCommand, "Bind", default);

        // If inventory reversal fails on first Release attempt, Ordering transaction rolls back safely
        inventory.FailReverse = true;
        await Assert.ThrowsAsync<OrderingException>(() => checkout.Execute(command, "Release", default));
        f.Db.ChangeTracker.Clear();
        Assert.Equal("Committed", (await f.Db.OrderItemReturns.SingleAsync()).Status);
        Assert.Equal(2, (await f.Db.OrderItems.SingleAsync(x => x.OrderItemId == orderItemId)).CancelledQuantity);

        // Retry Release succeeds, reverses inventory, restores item & task & order status
        inventory.FailReverse = false;
        await checkout.Execute(command, "Release", default);
        Assert.Equal(2, inventory.ReverseCalls);

        f.Db.ChangeTracker.Clear();
        var reversed = await f.Db.OrderItemReturns.SingleAsync();
        Assert.Equal("Reversed", reversed.Status);
        var restoredItem = await f.Db.OrderItems.Include(x => x.KitchenTasks).SingleAsync(x => x.OrderItemId == orderItemId);
        Assert.Equal(0, restoredItem.CancelledQuantity);
        Assert.Equal("Served", restoredItem.Status);
        var restoredTask = Assert.Single(restoredItem.KitchenTasks);
        Assert.Equal(10, restoredTask.Quantity);
        Assert.Equal("Served", restoredTask.Status);
        Assert.Equal(100000m, restoredTask.CookingCostSnapshot);
        Assert.Equal("Served", (await f.Db.Orders.SingleAsync(x => x.OrderId == orderId)).Status);
    }

    [Fact]
    public async Task FullLineReturn_CompleteCreationStillReadsCancelledOrderWithJointBillIdAndReversesCleanly()
    {
        using var f = new OrderingFlowTests.Fixture();
        var (orderId, orderItemId, _, hash) = await SeedServedCocaOrder(f, quantity: 4);

        var inventory = new FakeInventoryReturns { RestockResult = true, ReverseResult = true };
        var returnRepo = new OrderItemReturnRepository(f.Db);
        var billingOrders = new BillingOrderService(new OrderRepository(f.Db), new Sessions(f.Restaurant), new AllowOrderReportAccess(), returnRepo);
        var checkout = CreateCheckoutService(f, inventory);

        var jointBillId = Guid.NewGuid();
        var command = new JointCheckoutCommand
        {
            JointBillId = jointBillId,
            RestaurantId = f.Restaurant,
            Members = [new JointCheckoutMember(f.Session, jointBillId, hash)],
            Returns = [new JointCheckoutReturnItem(orderItemId, 4, "Tra het")]
        };

        await checkout.Execute(command, "Freeze", default);
        f.Db.ChangeTracker.Clear();
        Assert.Equal("Cancelled", (await f.Db.Orders.SingleAsync(x => x.OrderId == orderId)).Status);

        var forCreation = await billingOrders.GetBySession(f.Session, jointBillId, default);
        var line = Assert.Single(forCreation.Items);
        Assert.Equal(4, line.Quantity);
        Assert.Equal(4, line.CommittedReturnQuantity);
        Assert.Null(line.CogsSnapshot);

        await checkout.Execute(command, "Release", default);
        f.Db.ChangeTracker.Clear();
        Assert.Equal("Served", (await f.Db.Orders.SingleAsync(x => x.OrderId == orderId)).Status);
        Assert.Equal("Served", (await f.Db.OrderItems.SingleAsync(x => x.OrderItemId == orderItemId)).Status);
    }

    [Fact]
    public async Task Freeze_AllowsAnyConfirmedNonComboItemAndRejectsExcessOverPendingCancellation()
    {
        using var f = new OrderingFlowTests.Fixture();
        var (_, orderItemId, _, hash) = await SeedServedCocaOrder(f, quantity: 10, pendingCancelQuantity: 3);

        var checkout = CreateCheckoutService(f, new FakeInventoryReturns());
        await Assert.ThrowsAsync<OrderingException>(() => checkout.Execute(new JointCheckoutCommand
        {
            JointBillId = Guid.NewGuid(),
            RestaurantId = f.Restaurant,
            Members = [new JointCheckoutMember(f.Session, Guid.NewGuid(), hash)],
            Returns = [new JointCheckoutReturnItem(orderItemId, 8, "")]
        }, "Freeze", default));
    }

    private static JointCheckoutService CreateCheckoutService(
        OrderingFlowTests.Fixture f,
        ICookingInventoryClient inventory)
    {
        return new JointCheckoutService(
            new CheckoutLockRepository(f.Db),
            new OrderRepository(f.Db),
            new OrderingTransaction(new UnitOfWork<OrderingDbContext>(f.Db)),
            new AllowCheckoutAccess(f.User),
            new Sessions(f.Restaurant),
            new ReleaseAccess(),
            TimeProvider.System,
            new OrderItemReturnRepository(f.Db),
            inventory);
    }

    private static async Task<(Guid OrderId, Guid OrderItemId, Guid TaskId, string Hash)> SeedServedCocaOrder(
        OrderingFlowTests.Fixture f,
        int quantity,
        int pendingCancelQuantity = 0)
    {
        var orderId = Guid.NewGuid();
        var orderItemId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var orderItem = new OrderItem
        {
            OrderItemId = orderItemId,
            OrderId = orderId,
            ItemRef = f.Item,
            OriginalTableRef = f.Table,
            NameSnapshot = "Coca Cola lon",
            UnitPriceSnapshot = 15000m,
            Quantity = quantity,
            CancelledQuantity = 0,
            Status = "Served",
            KitchenTasks =
            [
                new KitchenTask
                {
                    KitchenTaskId = taskId,
                    OrderItemId = orderItemId,
                    KitchenStationId = f.Station,
                    BatchNumber = 1,
                    Quantity = quantity,
                    Status = "Served",
                    Priority = 1,
                    CookingCostSnapshot = quantity * 10000m,
                    QueuedAt = now,
                    CookingAt = now,
                    ReadyAt = now
                }
            ]
        };
        if (pendingCancelQuantity > 0)
        {
            orderItem.CancellationRequests.Add(new CancellationRequest
            {
                CancellationRequestId = Guid.NewGuid(),
                OrderItemId = orderItemId,
                Quantity = pendingCancelQuantity,
                Reason = "Cho huy",
                Source = "Waiter",
                RequestedByRef = f.User,
                Status = "Pending",
                RequestedAt = now
            });
        }

        f.Db.Orders.Add(new Order
        {
            OrderId = orderId,
            OrderNumber = $"ORD-{orderId:N}"[..16],
            TableSessionRef = f.Session,
            RestaurantRef = f.Restaurant,
            Channel = "DineIn",
            Status = "Served",
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            RequestHash = new string('a', 64),
            CreatedAt = now,
            OrderItems = [orderItem]
        });
        await f.Db.SaveChangesAsync();

        var hash = CheckoutHash.Compute(
        [
            new CheckoutHashLine(orderItemId, f.Item, quantity, 15000m, [])
        ]);
        return (orderId, orderItemId, taskId, hash);
    }

    private sealed class FakeInventoryReturns : ICookingInventoryClient
    {
        public bool RestockResult { get; set; }
        public bool ReverseResult { get; set; }
        public bool FailReverse { get; set; }
        public int RestockCalls { get; private set; }
        public int ReverseCalls { get; private set; }
        public List<ReturnRestockTask> LastRestockItems { get; private set; } = [];

        public Task<IReadOnlyDictionary<Guid, decimal>> DeductCookingIngredientsAsync(
            Guid cookingEventId, IReadOnlyList<KitchenTask> tasks, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        }

        public Task<bool> RestockForReturnAsync(Guid returnEventId, IReadOnlyList<ReturnRestockTask> items, CancellationToken ct)
        {
            RestockCalls++;
            LastRestockItems = items.ToList();
            return Task.FromResult(RestockResult);
        }

        public Task<bool> ReverseReturnAsync(Guid returnEventId, CancellationToken ct)
        {
            ReverseCalls++;
            if (FailReverse)
            {
                throw new OrderingException(409, "Ton kho khong du de hoan tac.");
            }

            return Task.FromResult(ReverseResult);
        }
    }

    private sealed class AllowCheckoutAccess(Guid actor) : ICheckoutAccess
    {
        public Task RequireAsync(Guid sessionId, string guestToken, bool write, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public Task<Guid> RequireActorAsync(Guid sessionId, bool write, CancellationToken ct)
        {
            return Task.FromResult(actor);
        }
    }

    private sealed class Sessions(Guid restaurantId) : IBillingSessionClient
    {
        public Task<Guid> GetRestaurantIdAsync(Guid sessionId, CancellationToken ct)
        {
            return Task.FromResult(restaurantId);
        }

        public Task<(Guid RestaurantId, Guid? CustomerRef)> GetSessionInfoAsync(Guid sessionId, CancellationToken ct)
        {
            return Task.FromResult((restaurantId, (Guid?)null));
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

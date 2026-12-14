using System.Text.Json;
using Billing.BLL.Implements;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.Tests;

public sealed class UnusedReturnBillTests
{
    [Fact]
    public async Task PreviewAddEditRemove_RecalculatesAndCreatesNoReservation()
    {
        await using var f = await JointBillTests.Fixture.Create();
        var firstSource = f.Sources[f.Request.PrimarySessionId];
        var secondSource = f.Sources.Values.Last();

        var cocaLine = firstSource.Items[0];
        cocaLine.Quantity = 10;
        cocaLine.IsReturnable = true;
        cocaLine.CogsSnapshot = 100m;
        var unitPrice = cocaLine.Item.BaseUnitPrice + cocaLine.Item.Options.Sum(o => o.ExtraPrice * o.Quantity);

        var otherLine = secondSource.Items[0];
        otherLine.Quantity = 2;
        otherLine.IsReturnable = false;
        var otherPrice = otherLine.Item.BaseUnitPrice + otherLine.Item.Options.Sum(o => o.ExtraPrice * o.Quantity);

        // Add return 2 of 10
        f.Request.Returns =
        [
            new JointBillReturnItem
            {
                OrderItemId = cocaLine.OrderItemId,
                Quantity = 2,
                Kind = "Unused",
                Reason = ""
            }
        ];
        var preview2 = await f.Preview();
        Assert.Equal("Preview", preview2.Status);
        Assert.Equal("Draft", preview2.ReturnStatus);
        Assert.True(preview2.CanEditReturns);
        Assert.True(preview2.CanCreate);
        Assert.Equal(8m * unitPrice + 2m * otherPrice, preview2.Preview.Bill.SubTotal);
        var previewCoca = preview2.Preview.Items.Single(x => x.OrderItemId == cocaLine.OrderItemId);
        Assert.Equal(10, previewCoca.Quantity);
        Assert.Equal(2, previewCoca.ReturnedQuantity);
        Assert.Equal(8, previewCoca.BillableQuantity);
        Assert.Equal(10, previewCoca.MaxReturnQuantity);
        Assert.Equal(0, f.Remote.Freezes);

        // Edit return 2 -> 4
        f.Request.Returns[0].Quantity = 4;
        var preview4 = await f.Preview();
        Assert.Equal(6m * unitPrice + 2m * otherPrice, preview4.Preview.Bill.SubTotal);

        // Remove returns
        f.Request.Returns.Clear();
        var preview0 = await f.Preview();
        Assert.Equal("None", preview0.ReturnStatus);
        Assert.Equal(10m * unitPrice + 2m * otherPrice, preview0.Preview.Bill.SubTotal);
        Assert.Empty(await f.Db.Bills.ToListAsync());
    }

    [Fact]
    public async Task ValidationRejectsNonReturnableExcessPendingAndAllReturned()
    {
        await using var f = await JointBillTests.Fixture.Create();
        var firstSource = f.Sources[f.Request.PrimarySessionId];
        var secondSource = f.Sources.Values.Last();

        firstSource.Items[0].Quantity = 10;
        firstSource.Items[0].IsReturnable = true;
        firstSource.Items[0].PendingCancellationQuantity = 2;
        secondSource.Items[0].IsReturnable = false;

        // Non-returnable item -> ItemNotReturnable
        f.Request.Returns = [new JointBillReturnItem { OrderItemId = secondSource.Items[0].OrderItemId, Quantity = 1 }];
        var nonReturnable = await Assert.ThrowsAsync<BillingException>(() => f.Preview());
        Assert.Equal("ItemNotReturnable", nonReturnable.Code);

        // Exceeds Quantity - PendingCancellationQuantity (10 - 2 = 8) -> ReturnQuantityExceeded
        f.Request.Returns = [new JointBillReturnItem { OrderItemId = firstSource.Items[0].OrderItemId, Quantity = 9 }];
        var exceeded = await Assert.ThrowsAsync<BillingException>(() => f.Preview());
        Assert.Equal("ReturnQuantityExceeded", exceeded.Code);

        // Invalid quantity 0 -> InvalidReturnQuantity
        f.Request.Returns = [new JointBillReturnItem { OrderItemId = firstSource.Items[0].OrderItemId, Quantity = 0 }];
        var invalidQty = await Assert.ThrowsAsync<BillingException>(() => f.Preview());
        Assert.Equal("InvalidReturnQuantity", invalidQty.Code);
    }

    [Fact]
    public async Task CreateLocksReturnsRecallKeepsBillAndCancelReversesForReCreate()
    {
        await using var f = await JointBillTests.Fixture.Create();
        var firstSource = f.Sources[f.Request.PrimarySessionId];
        var cocaLine = firstSource.Items[0];
        cocaLine.Quantity = 10;
        cocaLine.IsReturnable = true;
        cocaLine.CogsSnapshot = 100m;

        var postCreateSource = JsonSerializer.Deserialize<BillSourceDTO>(JsonSerializer.Serialize(firstSource))!;
        postCreateSource.Items[0].Quantity = 8;
        postCreateSource.Items[0].CogsSnapshot = 80m;

        f.Request.Returns =
        [
            new JointBillReturnItem
            {
                OrderItemId = cocaLine.OrderItemId,
                Quantity = 2,
                Kind = "Unused",
                Reason = "Tra 2 lon"
            }
        ];

        var created = await f.CreateBill();
        Assert.Equal("Prepared", created.Status);
        Assert.Equal("Committed", created.ReturnStatus);
        Assert.False(created.CanEditReturns);
        Assert.True(created.CanCancel);
        var billedCoca = created.Preview.Bill.Items.Single(x => x.OrderItemRef == cocaLine.OrderItemId);
        Assert.Equal(8m, billedCoca.Quantity);
        Assert.Equal(2, billedCoca.Item.ReturnedQuantity);
        Assert.Equal(80m, billedCoca.CogsSnapshot);

        // Once Ordering applies returns so session shows 8, BillService.GetById sees Current
        f.Sources[f.Request.PrimarySessionId] = postCreateSource;
        Assert.Equal("Current", (await f.BillService.GetById(created.BillId!.Value, default)).SourceStatus);

        // Print & Recall keeps old bill and CanEditReturns stays false
        await f.Service.Print(f.Restaurant, f.Id, default);
        var recalled = await f.Service.Recall(f.Restaurant, f.Id, default);
        Assert.Equal("Prepared", recalled.Status);
        Assert.Equal("Committed", recalled.ReturnStatus);
        Assert.False(recalled.CanEditReturns);
        Assert.Equal(created.BillId, recalled.BillId);

        // Unpaid PayOS QR is verified and cancelled before Cancel succeeds
        var qr = await f.CreateQr();
        Assert.True(qr.Created);

        var cancelled = await f.Service.Cancel(f.Restaurant, f.Id, default);
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal("Voided", cancelled.ReturnStatus);
        Assert.False(cancelled.CanEditReturns);

        // Old bill history preserved as Cancelled with its lines
        var oldBill = await f.Db.Bills.Include(b => b.BillLines).SingleAsync(b => b.BillId == created.BillId);
        Assert.Equal("Cancelled", oldBill.Status);
        Assert.Equal(2, oldBill.BillLines.Count);

        // After Ordering restores original qty (10), cashier can preview updated returns (3) and create new bill
        f.Sources[f.Request.PrimarySessionId] = firstSource;
        f.Id = Guid.NewGuid();
        f.Request.Returns[0].Quantity = 3;
        var reCreated = await f.CreateBill();
        Assert.NotEqual(oldBill.BillId, reCreated.BillId);
        var newBilledCoca = reCreated.Preview.Bill.Items.Single(x => x.OrderItemRef == cocaLine.OrderItemId);
        Assert.Equal(7m, newBilledCoca.Quantity);
        Assert.Equal(3, newBilledCoca.Item.ReturnedQuantity);
        Assert.Equal(2, await f.Db.Bills.CountAsync());
    }

    [Fact]
    public async Task CancelBlocksOnPaidPendingReconciliationAndPendingCashHandover()
    {
        // Case 1: PayOS paid -> AlreadyPaid
        await using (var f = await JointBillTests.Fixture.Create())
        {
            var firstLine = f.Sources[f.Request.PrimarySessionId].Items[0];
            firstLine.Quantity = 10;
            firstLine.IsReturnable = true;
            f.Request.Returns = [new JointBillReturnItem { OrderItemId = firstLine.OrderItemId, Quantity = 2 }];
            await f.CreateBill();
            firstLine.Quantity = 8;
            var qr = await f.CreateQr();
            f.Provider.Settle((long)qr.Payment.Amount);

            var paidErr = await Assert.ThrowsAsync<BillingException>(() => f.Service.Cancel(f.Restaurant, f.Id, default));
            Assert.Equal("AlreadyPaid", paidErr.Code);
        }

        // Case 2: PayOS ReviewRequired / PendingReconciliation
        await using (var f = await JointBillTests.Fixture.Create())
        {
            var firstLine = f.Sources[f.Request.PrimarySessionId].Items[0];
            firstLine.Quantity = 10;
            firstLine.IsReturnable = true;
            f.Request.Returns = [new JointBillReturnItem { OrderItemId = firstLine.OrderItemId, Quantity = 2 }];
            await f.CreateBill();
            firstLine.Quantity = 8;
            var qr = await f.CreateQr();
            var payment = await f.Db.Payments.SingleAsync(p => p.PaymentId == qr.Payment.PaymentId);
            payment.Status = PayOsStates.ReviewRequired;
            await f.Db.SaveChangesAsync();

            var reviewErr = await Assert.ThrowsAsync<BillingException>(() => f.Service.Cancel(f.Restaurant, f.Id, default));
            Assert.Equal("PendingReconciliation", reviewErr.Code);
            var statusView = await f.Service.GetById(f.Restaurant, f.Id, default);
            Assert.Equal("PendingReconciliation", statusView.Code);
            Assert.False(statusView.CanCancel);
        }

        // Case 3: Pending Cash Handover -> PendingCashHandover
        await using (var f = await JointBillTests.Fixture.Create())
        {
            var firstLine = f.Sources[f.Request.PrimarySessionId].Items[0];
            firstLine.Quantity = 10;
            firstLine.IsReturnable = true;
            f.Request.Returns = [new JointBillReturnItem { OrderItemId = firstLine.OrderItemId, Quantity = 2 }];
            var created = await f.CreateBill();

            var paymentId = Guid.NewGuid();
            f.Db.Payments.Add(new Payment
            {
                PaymentId = paymentId,
                BillId = created.BillId!.Value,
                CashShiftId = f.Request.CashShiftId,
                MethodCode = "Cash",
                Amount = created.Preview.Bill.TotalAmount,
                CashReceived = created.Preview.Bill.TotalAmount,
                ChangeAmount = 0m,
                Status = CashHandoverStatuses.PendingPayment,
                IdempotencyKey = Guid.NewGuid().ToString("N")
            });
            f.Db.CashHandovers.Add(new CashHandover
            {
                PaymentId = paymentId,
                WaiterUserRef = Guid.NewGuid(),
                Status = CashHandoverStatuses.Pending,
                CollectedAt = DateTime.UtcNow
            });
            await f.Db.SaveChangesAsync();

            var handoverErr = await Assert.ThrowsAsync<BillingException>(() => f.Service.Cancel(f.Restaurant, f.Id, default));
            Assert.Equal("PendingCashHandover", handoverErr.Code);
            var statusView = await f.Service.GetById(f.Restaurant, f.Id, default);
            Assert.Equal("PendingCashHandover", statusView.Code);
            Assert.False(statusView.CanCancel);
        }
    }

    [Fact]
    public async Task Cancel_WhenOrderingReleaseFails_StaysCancellingReversalPendingAndCompletesOnRetry()
    {
        await using var f = await JointBillTests.Fixture.Create();
        var firstLine = f.Sources[f.Request.PrimarySessionId].Items[0];
        firstLine.Quantity = 10;
        firstLine.IsReturnable = true;
        f.Request.Returns = [new JointBillReturnItem { OrderItemId = firstLine.OrderItemId, Quantity = 2 }];

        await f.CreateBill();
        f.Remote.FailRelease = true;
        await Assert.ThrowsAsync<BillingException>(() => f.Service.Cancel(f.Restaurant, f.Id, default));

        var pending = await f.Service.GetById(f.Restaurant, f.Id, default);
        Assert.Equal("Cancelling", pending.Status);
        Assert.Equal("ReversalPending", pending.ReturnStatus);
        Assert.True(pending.CanCancel);

        f.Remote.FailRelease = false;
        var completed = await f.Service.Cancel(f.Restaurant, f.Id, default);
        Assert.Equal("Cancelled", completed.Status);
        Assert.Equal("Voided", completed.ReturnStatus);
    }

    [Fact]
    public async Task CheckoutSourceClientBindAsync_WhenBillHasReturns_SendsPostReturnHashes()
    {
        await using var f = await JointBillTests.Fixture.Create();
        var primaryLine = f.Sources[f.Request.PrimarySessionId].Items[0];
        primaryLine.Quantity = 1;
        primaryLine.IsReturnable = true;

        f.Request.Returns = [new JointBillReturnItem { OrderItemId = primaryLine.OrderItemId, Quantity = 1 }];
        var created = await f.CreateBill();

        var group = await f.Db.Set<JointBill>().SingleAsync(x => x.JointBillId == f.Id);
        var plan = JsonSerializer.Deserialize<JointBillPlan>(group.PlanJson)!;
        var expectedPostHash = plan.PostReturnHashes[f.Request.PrimarySessionId];
        Assert.NotEqual(plan.Hashes[f.Request.PrimarySessionId], expectedPostHash);

        var spy = new SpyJointCheckoutSource();
        var client = new Billing.API.Clients.CheckoutSourceClient(
            null!,
            new Microsoft.AspNetCore.Http.HttpContextAccessor(),
            Microsoft.Extensions.Options.Options.Create(new Billing.API.Settings.RestaurantAccessSettings()),
            new Billing.DAL.Implements.JointBillRepository(f.Db),
            spy);

        await client.BindAsync(f.Request.PrimarySessionId, f.Id, created.BillId!.Value, new string('0', 64), default);

        Assert.NotNull(spy.LastBindCommand);
        var member = Assert.Single(spy.LastBindCommand!.Members, m => m.TableSessionId == f.Request.PrimarySessionId);
        Assert.Equal(expectedPostHash, member.SourceHash);
    }

    private sealed class SpyJointCheckoutSource : Billing.BLL.Interfaces.IJointCheckoutSourceClient
    {
        public Shared.Common.Billing.JointCheckoutCommand? LastBindCommand { get; private set; }

        public Task FreezeAsync(Shared.Common.Billing.JointCheckoutCommand command, CancellationToken ct) => Task.CompletedTask;
        public Task ReleaseAsync(Shared.Common.Billing.JointCheckoutCommand command, CancellationToken ct) => Task.CompletedTask;
        public Task BindAsync(Shared.Common.Billing.JointCheckoutCommand command, CancellationToken ct)
        {
            LastBindCommand = command;
            return Task.CompletedTask;
        }
    }
}

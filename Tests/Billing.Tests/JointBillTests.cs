using System.Text.Json;
using Billing.BLL.Implements;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Implements;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Common.Billing;
using Shared.Common.Realtime;
using Shared.Persistence.Notifications;
using Shared.Persistence.UnitOfWorks;

namespace Billing.Tests;

public sealed class JointBillTests
{
    [Fact]
    public async Task PreviewDeduplicatesMergedSessionsAndCreatesNoInvoiceOrLock()
    {
        await using var f = await Fixture.Create();
        f.Request.TableSessionIds.Add(f.Request.PrimarySessionId);
        var result = await f.Preview();
        Assert.Equal(2, result.Preview.Sessions.Count);
        Assert.Equal(f.Request.PrimarySessionId, result.Preview.Sessions[0].TableSessionId);
        Assert.Equal(f.Sources.Values.Sum(value => value.Items.Sum(line => line.Quantity *
            (line.Item.BaseUnitPrice + line.Item.Options.Sum(option => option.ExtraPrice * option.Quantity)))),
            result.Preview.Bill.SubTotal);
        Assert.Empty(await f.Db.Bills.ToListAsync());
        Assert.Empty(await f.Db.BillCheckouts.ToListAsync());
        Assert.Empty(await f.Db.Set<JointBill>().ToListAsync());
        Assert.Equal(result.Preview.Bill.TotalAmount, result.Preview.Sessions.Sum(value => value.TotalAmount));
        Assert.Equal("T06", result.Preview.Bill.Items[0].SourceTableCode);
        Assert.Equal(0, f.Remote.Freezes);
    }

    [Fact]
    public async Task ItemCollectionPreviewQuotesPartWithoutCreatingInvoiceOrReservation()
    {
        await using var f = await Fixture.Create();
        f.Request.TableSessionIds.Clear();
        var item = f.Sources[f.Request.PrimarySessionId].Items[0];
        item.Quantity = 5;
        f.Request.CollectionPreviewItems = [new SessionCollectionPreviewItem(item.OrderItemId, 1)];

        var result = await f.Preview();
        var quote = Assert.IsType<SessionCollectionPreview>(result.Preview.ItemCollection);
        Assert.True(quote.ToCollect.TotalAmount > 0);
        Assert.Equal(result.Preview.Bill.TotalAmount, quote.ToCollect.TotalAmount + quote.RemainingAfter.TotalAmount);
        var line = Assert.Single(quote.Items);
        Assert.Equal(5m, line.RemainingQuantity);
        Assert.Equal(0m, line.ReservedQuantity);
        Assert.Empty(await f.Db.Bills.ToListAsync());
        Assert.Empty(await f.Db.BillCheckouts.ToListAsync());
        Assert.Empty(await f.Db.Set<PaymentCollection>().ToListAsync());
        Assert.Equal(0, f.Remote.Freezes);
        await Assert.ThrowsAsync<BillingException>(() => f.Service.Create(f.Restaurant, f.Id, f.Request, default));
    }

    [Fact]
    public async Task ItemCollectionDraftReservesOnceAndCancelReleasesSplitBill()
    {
        await using var f = await Fixture.Create();
        f.Request.TableSessionIds.Clear();
        var item = f.Sources[f.Request.PrimarySessionId].Items[0];
        item.Quantity = 5;
        f.Request.CollectionPreviewItems = [new SessionCollectionPreviewItem(item.OrderItemId, 1)];
        var preview = await f.Preview();
        f.Request.PreviewToken = preview.Preview.ItemCollection!.PreviewToken;

        var created = await f.Service.CreateItemCollection(f.Restaurant, f.Id, f.Request, default);
        var replay = await f.Service.CreateItemCollection(f.Restaurant, f.Id, f.Request, default);
        Assert.Equal(created.ItemCollectionDraft!.CollectionId, replay.ItemCollectionDraft!.CollectionId);
        await Assert.ThrowsAsync<BillingException>(() =>
            f.Service.CreateItemCollection(f.Restaurant, Guid.NewGuid(), f.Request, default));
        f.Request.CollectionPreviewItems.Clear();
        var held = await f.Preview();
        var heldLine = Assert.Single(held.Preview.ItemCollection!.Items);
        Assert.Equal(1m, heldLine.ReservedQuantity);
        Assert.Equal(5m, heldLine.RemainingQuantity);
        Assert.Equal(4m, heldLine.AvailableQuantity);
        f.Request.CollectionPreviewItems = null;
        var counterPreview = await f.Preview();
        Assert.False(counterPreview.CanCreate);
        Assert.False(counterPreview.CanEditReturns);
        Assert.Equal(f.Id, counterPreview.ItemCollectionDraft!.CollectionId);
        f.Request.CollectionPreviewItems = [];


        var cancelled = await f.Service.CancelItemCollection(f.Restaurant, f.Id, f.Request, default);
        Assert.Equal("Cancelled", cancelled.Status);
        var released = await f.Preview();
        Assert.Equal(5m, Assert.Single(released.Preview.ItemCollection!.Items).RemainingQuantity);
        Assert.Equal("Cancelled", (await f.Db.Bills.SingleAsync()).Status);
        Assert.Empty(await f.Db.BillCheckouts.ToListAsync());
        Assert.Equal(0, f.Remote.Freezes);
    }

    [Fact]
    public async Task ItemCollectionCashSettlesOnlySelectedQuantityOnce()
    {
        await using var f = await Fixture.Create();
        f.Request.TableSessionIds.Clear();
        var item = f.Sources[f.Request.PrimarySessionId].Items[0];
        item.Quantity = 5;
        f.Request.CollectionPreviewItems = [new SessionCollectionPreviewItem(item.OrderItemId, 1)];
        var quote = (await f.Preview()).Preview.ItemCollection!;
        f.Request.PreviewToken = quote.PreviewToken;
        await f.Service.CreateItemCollection(f.Restaurant, f.Id, f.Request, default);
        var request = new CollectionPaymentRequest
        {
            CashShiftId = f.Request.CashShiftId, CashReceived = decimal.Ceiling(quote.ToCollect.TotalAmount)
        };
        var key = Guid.NewGuid().ToString();
        var checkouts = new BillCheckoutRepository(f.Db);
        Assert.Null(await checkouts.GetBillIdAsync(f.Request.PrimarySessionId, default));
        var result = await f.SplitPayments.PayCash(f.Restaurant, f.Id, key, request, default);
        Assert.Equal("Paid", result.Status);
        await f.SplitPayments.PayCash(f.Restaurant, f.Id, key, request, default);
        Assert.Equal(quote.ToCollect.TotalAmount, (await f.Db.Payments.SingleAsync()).Amount);
        Assert.Equal(1m, (await f.Db.BillLines.SingleAsync()).Quantity);
        Assert.NotNull((await f.Db.Set<SessionItemCollectionDraft>().SingleAsync()).PaidAt);
        Assert.False(await checkouts.HasPaymentOrFinalBillAsync(f.Request.PrimarySessionId, default));
        Assert.False(await new BillRepository(f.Db).SessionHasBillAsync(f.Request.PrimarySessionId, default));
        Assert.Empty(await f.Db.BillCheckouts.ToListAsync());
        await Assert.ThrowsAsync<BillingException>(() => f.Service.CancelItemCollection(f.Restaurant, f.Id, f.Request, default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ItemCollectionQrRequiresProviderConfirmation(bool paid)
    {
        await using var f = await Fixture.Create();
        f.Request.TableSessionIds.Clear();
        var item = f.Sources[f.Request.PrimarySessionId].Items[0];
        item.Quantity = 5;
        f.Request.CollectionPreviewItems = [new SessionCollectionPreviewItem(item.OrderItemId, 1)];
        var quote = (await f.Preview()).Preview.ItemCollection!;
        f.Request.PreviewToken = quote.PreviewToken;
        await f.Service.CreateItemCollection(f.Restaurant, f.Id, f.Request, default);
        var result = await f.SplitPayments.CreatePayOs(f.Restaurant, f.Id, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest { CashShiftId = f.Request.CashShiftId }, default);
        Assert.Equal("Pending", Assert.Single(result.Attempts).Status);
        await Assert.ThrowsAsync<BillingException>(() => f.Service.CancelItemCollection(f.Restaurant, f.Id, f.Request, default));
        if (paid)
        {
            f.Provider.Settle((long)quote.ToCollect.TotalAmount);
        }
        var final = await f.SplitPayments.Reconcile(f.Restaurant, f.Id, !paid, default);
        if (paid)
        {
            Assert.Equal("Paid", final.Status);
            await f.SplitPayments.Reconcile(f.Restaurant, f.Id, false, default);
            Assert.Equal(quote.ToCollect.TotalAmount, (await f.Db.Payments.SingleAsync()).Amount);
        }
        else
        {
            Assert.Equal("Cancelled", Assert.Single(final.Attempts).Status);
            await f.Service.CancelItemCollection(f.Restaurant, f.Id, f.Request, default);
            Assert.Empty(await f.Db.Payments.ToListAsync());
        }
        Assert.Empty(await f.Db.BillCheckouts.ToListAsync());
    }

    [Fact]
    public async Task ItemCollectionRejectsStaleQuoteBeforeHoldingAnyItem()
    {
        await using var f = await Fixture.Create();
        f.Request.TableSessionIds.Clear();
        var item = f.Sources[f.Request.PrimarySessionId].Items[0];
        item.Quantity = 5;
        f.Request.CollectionPreviewItems = [new SessionCollectionPreviewItem(item.OrderItemId, 1)];
        var first = await f.Preview();
        f.Request.PreviewToken = first.Preview.ItemCollection!.PreviewToken;
        item.Quantity = 4;

        var changed = await f.Service.CreateItemCollection(f.Restaurant, f.Id, f.Request, default);

        Assert.Equal(409, changed.HttpStatus);
        Assert.Equal("PreviewChanged", changed.Code);
        Assert.NotEqual(f.Request.PreviewToken, changed.Preview.ItemCollection!.PreviewToken);
        Assert.Empty(await f.Db.Set<SessionItemCollectionDraft>().ToListAsync());
        Assert.Empty(await f.Db.Bills.ToListAsync());
        Assert.Equal(0, f.Remote.Freezes);
    }

    [Fact]
    public async Task ChangedPreviewReturnsNewNumbersBeforeCreatingAnyReservation()
    {
        await using var f = await Fixture.Create();
        await f.Preview();
        f.Sources.Values.Last().Items[0].Quantity++;
        var result = await f.Service.Create(f.Restaurant, f.Id, f.Request, default);
        Assert.Equal(409, result.HttpStatus);
        Assert.Equal("PreviewChanged", result.Code);
        Assert.NotEqual(f.Request.PreviewToken, result.Preview.PreviewToken);
        Assert.Empty(await f.Db.Bills.ToListAsync());
        Assert.Empty(await f.Db.BillCheckouts.ToListAsync());
    }

    [Fact]
    public async Task CreateAndReplayKeepOneBillAndEveryOriginalItemSessionAndTable()
    {
        await using var f = await Fixture.Create();
        var result = await f.CreateBill();
        var replay = await f.Service.Create(f.Restaurant, f.Id, f.Request, default);
        Assert.Equal(result.BillId, replay.BillId);
        var bill = await f.Db.Bills.Include(value => value.BillLines).SingleAsync();
        Assert.Equal(2, bill.BillLines.Select(line => line.TableSessionRef).Distinct().Count());
        Assert.Equal(f.Sources.Values.SelectMany(value => value.Items).Select(value => value.OriginalTableId).Order(),
            bill.BillLines.Select(value => value.OriginalTableRef).Order());
        Assert.All(await f.Db.BillCheckouts.ToListAsync(), value =>
        {
            Assert.Equal(bill.BillId, value.BillId);
            Assert.Equal("Prepared", value.Status);
        });
        Assert.Equal("Current", (await f.BillService.GetById(bill.BillId, default)).SourceStatus);
        f.Request.VoucherCode = "DIFFERENT";
        var error = await Assert.ThrowsAsync<BillingException>(() => f.Service.Create(f.Restaurant, f.Id, f.Request, default));
        Assert.Equal("IdempotencyConflict", error.Code);
    }

    [Fact]
    public async Task LostFreezeReplyResumesDurableRequestWithoutCreatingPartialBill()
    {
        await using var f = await Fixture.Create();
        await f.Preview();
        f.Remote.FailFreeze = true;
        await Assert.ThrowsAsync<BillingException>(() => f.Service.Create(f.Restaurant, f.Id, f.Request, default));
        Assert.Empty(await f.Db.Bills.ToListAsync());
        Assert.Equal(2, await f.Db.BillCheckouts.CountAsync());
        Assert.Equal("Preparing", (await f.Db.Set<JointBill>().SingleAsync()).Status);
        f.Remote.FailFreeze = false;
        Assert.Equal("Prepared", (await f.Service.Create(f.Restaurant, f.Id, f.Request, default)).Status);
        Assert.Single(await f.Db.Bills.ToListAsync());
    }

    [Fact]
    public async Task CancelKeepsAuditAndReleasesAllSessionsOnlyAfterOrderingConfirms()
    {
        await using var f = await Fixture.Create();
        await f.CreateBill();
        f.Remote.FailRelease = true;
        await Assert.ThrowsAsync<BillingException>(() => f.Service.Cancel(f.Restaurant, f.Id, default));
        Assert.All(await f.Db.BillCheckouts.ToListAsync(), value => Assert.Null(value.ReleasedAt));
        f.Remote.FailRelease = false;
        var cancelled = await f.Service.Cancel(f.Restaurant, f.Id, default);
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.All(await f.Db.BillCheckouts.ToListAsync(), value => Assert.NotNull(value.ReleasedAt));
        Assert.Equal("Cancelled", (await f.Db.Bills.SingleAsync()).Status);
        await f.Service.Cancel(f.Restaurant, f.Id, default);
        f.Id = Guid.NewGuid();
        await f.Preview();
        var next = await f.Service.Create(f.Restaurant, f.Id, f.Request, default);
        Assert.Equal("Prepared", next.Status);
        Assert.Equal(2, await f.Db.Bills.CountAsync());
        Assert.Equal(2, await f.Db.BillCheckouts.CountAsync(value => value.ReleasedAt == null));
    }

    [Fact]
    public async Task PrintRecallAndVoucherUseSameInvoiceWithCombinedTaxAndDiscount()
    {
        await using var f = await Fixture.Create();
        await f.CreateBill();
        await f.Service.Print(f.Restaurant, f.Id, default);
        Assert.Equal("RecallRequired", (await Assert.ThrowsAsync<BillingException>(() =>
            f.Vouchers.ApplyVoucher(f.Id, "SAVE", default))).Code);
        await f.Service.Recall(f.Restaurant, f.Id, default);
        var applied = await f.Vouchers.ApplyVoucher(f.Id, "SAVE", default);
        Assert.Equal(10m, applied.DiscountAmount);
        Assert.Equal(decimal.Round(applied.SubTotal - 10m + applied.VatAmount + applied.ServiceAmount, 0,
            MidpointRounding.AwayFromZero), applied.TotalAmount);
        await f.Service.Print(f.Restaurant, f.Id, default);
        Assert.Equal(2, await f.Db.ReceiptPrints.CountAsync());
        Assert.Single(await f.Db.Bills.ToListAsync());
        Assert.All(await f.Db.BillCheckouts.ToListAsync(), value => Assert.Equal("Presented", value.Status));
    }

    [Fact]
    public async Task PendingQrIsAutomaticallyVerifiedAndCancelledBeforeRecall()
    {
        await using var f = await Fixture.Create();
        await f.CreateBill();
        var qr = await f.CreateQr();
        await f.Service.Print(f.Restaurant, f.Id, default);
        await f.Service.Recall(f.Restaurant, f.Id, default);
        Assert.True((await f.PayOs.GetById(qr.Payment.PaymentId, default)).IsVerifiedZero);
        Assert.False((await f.Service.GetById(f.Restaurant, f.Id, default)).CanPay);
        Assert.True(f.Provider.CancelCalls > 0);
        Assert.Single(await f.Db.Bills.ToListAsync());
    }

    [Fact]
    public async Task UncertainProviderDoesNotUnlockOrPermitMoneyChanges()
    {
        await using var f = await Fixture.Create();
        await f.CreateBill();
        await f.CreateQr();
        await f.Service.Print(f.Restaurant, f.Id, default);
        f.Provider.Offline = true;
        var error = await Assert.ThrowsAsync<BillingException>(() => f.Service.Cancel(f.Restaurant, f.Id, default));
        Assert.Equal("PendingReconciliation", error.Code);
        Assert.All(await f.Db.BillCheckouts.ToListAsync(), value => Assert.Null(value.ReleasedAt));
        Assert.Equal("Unpaid", (await f.Db.Bills.SingleAsync()).Status);
    }

    [Fact]
    public async Task PaymentDetectedDuringCancelPaysAllCheckoutsAndBlocksCancellation()
    {
        await using var f = await Fixture.Create();
        await f.CreateBill();
        await f.CreateQr();
        await f.Service.Print(f.Restaurant, f.Id, default);
        f.Provider.Settle((long)f.Provider.Value!.Amount);
        var error = await Assert.ThrowsAsync<BillingException>(() => f.Service.Cancel(f.Restaurant, f.Id, default));
        Assert.Equal("AlreadyPaid", error.Code);
        Assert.Equal("Paid", (await f.Db.Bills.SingleAsync()).Status);
        Assert.All(await f.Db.BillCheckouts.ToListAsync(), value => Assert.Equal("Paid", value.Status));
        Assert.Single(await f.Db.Payments.ToListAsync());
        Assert.Equal(f.Sources.Keys.Order(), f.Closure.Calls.Select(value => value.SessionId).Distinct().Order());
        var rows = await f.Db.Set<NotificationOutbox>().AsNoTracking()
            .Where(value => value.EventKey.StartsWith(CashierRealtimeOutbox.Prefix)).ToArrayAsync();
        var paid = Assert.Single(rows.Select(value => JsonSerializer.Deserialize<CashierStateEvent>(value.Payload)!),
            value => value.Action == "joint_bill_paid");
        Assert.Equal("Paid", paid.Status);
        Assert.Equal(f.Id, paid.JointBillId);
        Assert.Equal(f.Sources.Keys.Order(), paid.TableSessionIds.Order());
    }

    [Fact]
    public async Task CashUsesOneReceiptAndAllSessionsCanFinishIndependently()
    {
        await using var f = await Fixture.Create();
        var result = await f.CreateBill();
        await f.Service.Print(f.Restaurant, f.Id, default);
        var body = new CreateCashPaymentDTO
        {
            CheckoutId = f.Id,
            CashShiftId = f.Request.CashShiftId,
            CashReceived = result.Preview.Bill.TotalAmount + 100m
        };
        var key = Guid.NewGuid().ToString();
        var first = await f.Cash.PayCash(f.Id, key, body, default);
        var replay = await f.Cash.PayCash(f.Id, key, body, default);
        Assert.Equal(first.Payment.PaymentId, replay.Payment.PaymentId);
        Assert.False(replay.Created);
        Assert.Equal(100m, first.Payment.ChangeAmount);
        Assert.Equal(f.Sources.Keys.Order(), f.Closure.Calls.Select(value => value.SessionId).Distinct().Order());
        Assert.All(f.Closure.Calls, value => Assert.Equal(f.Restaurant, value.RestaurantId));
        Assert.Single(await f.Db.CashMovements.ToListAsync());
        var realtime = (await f.Db.Set<NotificationOutbox>().AsNoTracking()
            .Where(value => value.EventKey.StartsWith(CashierRealtimeOutbox.Prefix)).ToArrayAsync())
            .Select(value => JsonSerializer.Deserialize<CashierStateEvent>(value.Payload)!).ToArray();
        var paidEvent = Assert.Single(realtime.Where(value => value.Action == "joint_bill_paid"));
        Assert.Equal("Paid", paidEvent.Status);
        Assert.Equal(f.Sources.Keys.Order(), paidEvent.TableSessionIds.Order());
        var settlement = new PaymentSettlementService(new BillRepository(f.Db), new BillCheckoutRepository(f.Db),
            new PaymentRepository(f.Db), new UnitOfWork<BillingDbContext>(f.Db), Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }));
        foreach (var session in f.Sources.Values)
        {
            Assert.NotNull(await settlement.GetVerifiedCheckout(f.Restaurant, session.TableSessionId, default));
        }

        Assert.Equal("AlreadyPaid", (await Assert.ThrowsAsync<BillingException>(() =>
            f.Service.Recall(f.Restaurant, f.Id, default))).Code);
    }

    [Fact]
    public async Task ThreeDigitCodeIsNeverAcceptedForLoyaltyAndConflictingCustomersNeedConfirmation()
    {
        await using var f = await Fixture.Create();
        f.Request.PhoneNumber = "123";
        Assert.Equal("InvalidLoyaltyPhone", (await Assert.ThrowsAsync<BillingException>(() => f.Preview())).Code);
        f.Request.PhoneNumber = null;
        foreach (var source in f.Sources.Values)
        {
            source.CustomerRef = Guid.NewGuid();
        }

        var preview = await f.Preview();
        Assert.True(preview.Preview.RequiresCustomerConfirmation);
        Assert.Equal("LoyaltyConfirmationRequired", (await Assert.ThrowsAsync<BillingException>(() =>
            f.Service.Create(f.Restaurant, f.Id, f.Request, default))).Code);
    }

    [Fact]
    public async Task FailedPointReleaseKeepsCancellationRetryableUntilAllCleanupCompletes()
    {
        await using var f = await Fixture.Create();
        await f.CreateBill();
        f.FailCustomerCancellation(true);
        await Assert.ThrowsAsync<BillingException>(() => f.Service.Cancel(f.Restaurant, f.Id, default));
        Assert.Equal("Cancelling", (await f.Db.Set<JointBill>().SingleAsync()).Status);
        Assert.All(await f.Db.BillCheckouts.ToListAsync(), value => Assert.Null(value.ReleasedAt));
        f.FailCustomerCancellation(false);
        Assert.Equal("Cancelled", (await f.Service.Cancel(f.Restaurant, f.Id, default)).Status);
        Assert.All(await f.Db.BillCheckouts.ToListAsync(), value => Assert.NotNull(value.ReleasedAt));
    }

    [Fact]
    public async Task VoucherPreviewAndExistingApplyEndpointUseTheSameRule()
    {
        await using var f = await Fixture.Create();
        await f.Db.Database.ExecuteSqlRawAsync("UPDATE Voucher SET MaximumDiscount = 5 WHERE NormalizedVoucherCode = 'SAVE'");
        f.Request.VoucherCode = "SAVE";
        var created = await f.CreateBill();
        var adjustment = Assert.Single(created.Preview.Bill.Adjustments);
        Assert.Equal(10m, adjustment.Amount);
        await f.Vouchers.RemoveVoucher(f.Id, adjustment.VoucherId!.Value, default);
        var applied = await f.Vouchers.ApplyVoucher(f.Id, "SAVE", default);
        Assert.Equal(created.Preview.Bill.TotalAmount, applied.TotalAmount);
    }

    [Fact]
    public async Task CreationKeepsFreshCookingCostsWhenPayableQuoteHasNotChanged()
    {
        await using var f = await Fixture.Create();
        await f.Preview();
        foreach (var source in f.Sources.Values)
        {
            source.Items[0].CogsSnapshot = 42.50m;
            source.Items[0].Item.Status = "Served";
        }

        var result = await f.Service.Create(f.Restaurant, f.Id, f.Request, default);
        Assert.True(result.Preview.Bill.HasCompleteCogs);
        Assert.All(result.Preview.Bill.Items, item =>
        {
            Assert.Equal(42.50m, item.CogsSnapshot);
            Assert.Equal("Served", item.Item.Status);
        });
    }

    [Fact]
    public async Task PendingItemsRemainVisibleWithoutEnteringTotalsAndInvalidateTheToken()
    {
        await using var f = await Fixture.Create();
        var before = await f.Preview();
        var source = f.Sources.Values.First();
        var pending = JsonSerializer.Deserialize<BillSourceLineDTO>(JsonSerializer.Serialize(source.Items[0]))!;
        pending.OrderItemId = Guid.NewGuid();
        pending.OrderStatus = "PendingConfirmation";
        source.PendingOrderCount = 1;
        source.PendingItems.Add(pending);
        var stale = await f.Service.Create(f.Restaurant, f.Id, f.Request, default);
        Assert.Equal("PreviewChanged", stale.Code);
        Assert.Empty(await f.Db.Bills.ToListAsync());
        var preview = await f.Preview();
        Assert.Equal("PendingOrders", preview.Code);
        Assert.False(preview.CanCreate);
        Assert.Equal(before.Preview.Bill.TotalAmount, preview.Preview.Bill.TotalAmount);
        var row = Assert.Single(preview.Preview.Items.Where(value => !value.IsBillable));
        Assert.Equal("PendingConfirmation", row.OrderStatus);
        Assert.Null(row.BillableLineTotal);
        Assert.Equal("T06", row.SourceTableCode);
        Assert.Equal("PendingOrders", (await Assert.ThrowsAsync<BillingException>(() =>
            f.Service.Create(f.Restaurant, f.Id, f.Request, default))).Code);
        source.PendingItems.Clear();
        source.PendingOrderCount = 0;
        pending.OrderStatus = "Confirmed";
        source.Items.Add(pending);
        Assert.Equal("PreviewChanged", (await f.Service.Create(f.Restaurant, f.Id, f.Request, default)).Code);
        Assert.True((await f.Preview()).CanCreate);
    }

    [Fact]
    public async Task JointBillEventsContainEverySessionAndCommittedLifecycleStatus()
    {
        await using var f = await Fixture.Create();
        await f.CreateBill();
        await f.Service.Print(f.Restaurant, f.Id, default);
        await f.Service.Recall(f.Restaurant, f.Id, default);
        await f.Service.Cancel(f.Restaurant, f.Id, default);
        var events = (await f.Db.Set<NotificationOutbox>().AsNoTracking()
            .Where(value => value.EventKey.StartsWith(CashierRealtimeOutbox.Prefix)).ToArrayAsync())
            .Select(value => JsonSerializer.Deserialize<CashierStateEvent>(value.Payload)!).ToArray();
        foreach (var pair in new[]
        {
            ("joint_bill_created", "Prepared"), ("joint_bill_printed", "Printed"),
            ("joint_bill_recalled", "Prepared"), ("joint_bill_cancelled", "Cancelled")
        })
        {
            var value = Assert.Single(events.Where(value => value.Action == pair.Item1));
            Assert.Equal(pair.Item2, value.Status);
            Assert.Equal(f.Restaurant, value.RestaurantId);
            Assert.Equal(f.Id, value.JointBillId);
            Assert.NotNull(value.BillId);
            Assert.Equal(f.Sources.Keys.Order(), value.TableSessionIds.Order());
        }

        var count = events.Length;
        await f.Service.Cancel(f.Restaurant, f.Id, default);
        Assert.Equal(count, await f.Db.Set<NotificationOutbox>()
            .CountAsync(value => value.EventKey.StartsWith(CashierRealtimeOutbox.Prefix)));
    }

    [Fact]
    public async Task RealtimeOutboxRollsBackWithBusinessTransaction()
    {
        await using var f = await Fixture.Create();
        await using (var transaction = await f.Db.Database.BeginTransactionAsync())
        {
            CashierRealtimeOutbox.Enqueue(f.Db, new CashierStateEvent
            {
                RestaurantId = f.Restaurant,
                Scope = "orders",
                OrderId = Guid.NewGuid(),
                TableSessionIds = [f.Request.PrimarySessionId],
                Action = "order_created",
                Status = "PendingConfirmation"
            });
            await f.Db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        f.Db.ChangeTracker.Clear();
        Assert.Empty(await f.Db.Set<NotificationOutbox>()
            .Where(value => value.EventKey.StartsWith(CashierRealtimeOutbox.Prefix)).ToArrayAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedJointPaymentAuthorizesAndClosesEvenAnEmptySecondarySession(bool payOs)
    {
        await using var f = await Fixture.Create();
        f.Sources.Values.Last().Items.Clear();
        var created = await f.CreateBill();
        if (payOs)
        {
            var qr = await f.CreateQr();
            f.Provider.Settle((long)f.Provider.Value!.Amount);
            await f.PayOs.Synchronize(qr.Payment.PaymentId, default);
        }
        else
        {
            await f.Service.Print(f.Restaurant, f.Id, default);
            await f.Cash.PayCash(f.Id, Guid.NewGuid().ToString(), new CreateCashPaymentDTO
            {
                CheckoutId = f.Id,
                CashShiftId = f.Request.CashShiftId,
                CashReceived = created.Preview.Bill.TotalAmount
            }, default);
        }

        Assert.Equal(f.Sources.Keys.Order(), f.Closure.Calls.Select(value => value.SessionId).Distinct().Order());
        var settlement = new PaymentSettlementService(new BillRepository(f.Db), new BillCheckoutRepository(f.Db),
            new PaymentRepository(f.Db), new UnitOfWork<BillingDbContext>(f.Db), Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }));
        foreach (var session in f.Sources.Keys)
        {
            Assert.NotNull(await settlement.GetVerifiedCheckout(f.Restaurant, session, default));
        }

        Assert.Null(await settlement.GetVerifiedCheckout(f.Restaurant, Guid.NewGuid(), default));
        Assert.Null(await settlement.GetVerifiedCheckout(Guid.NewGuid(), f.Request.PrimarySessionId, default));
    }

    internal sealed class Fixture : IAsyncDisposable, IBillSourceClient, IBillingSessionDisplayClient, ICheckoutSourceClient
    {
        private readonly BillServiceTests.BillFixture core;
        public BillingDbContext Db => core.Db;
        public Guid Restaurant => core.Source.Value.RestaurantId;
        public Guid Id { get; set; } = Guid.NewGuid();
        public Dictionary<Guid, BillSourceDTO> Sources { get; } = [];
        private Dictionary<Guid, Guid> TableIds { get; } = [];
        public JointBillRequest Request { get; } = new();
        public Remote Remote { get; } = new();
        public TestPaidSessionClosureClient Closure { get; } = new();
        public PayOsPaymentServiceTests.FakeProvider Provider { get; } = new();
        public JointBillService Service { get; private set; } = null!;
        public BillService BillService { get; private set; } = null!;
        public VoucherService Vouchers { get; private set; } = null!;
        public PayOsPaymentService PayOs { get; private set; } = null!;
        public PaymentCollectionPaymentService SplitPayments { get; private set; } = null!;
        public PaymentService Cash { get; private set; } = null!;

        private Fixture(BillServiceTests.BillFixture core)
        {
            this.core = core;
        }

        public static async Task<Fixture> Create()
        {
            var f = new Fixture(await BillServiceTests.BillFixture.Create());
            var first = f.core.Source.Value;
            f.Sources.Add(first.TableSessionId, first);
            var second = JsonSerializer.Deserialize<BillSourceDTO>(JsonSerializer.Serialize(first))!;
            second.TableSessionId = Guid.NewGuid();
            second.Items[0].OrderItemId = Guid.NewGuid();
            second.Items[0].OriginalTableId = Guid.NewGuid();
            f.Sources.Add(second.TableSessionId, second);
            foreach (var source in f.Sources.Values)
            {
                f.TableIds[source.TableSessionId] = source.Items[0].OriginalTableId;
            }
            var register = new CashRegister
            {
                CashRegisterId = Guid.NewGuid(),
                RestaurantId = f.Restaurant,
                Code = "MAIN"
            };
            var shift = new CashShift
            {
                CashShiftId = Guid.NewGuid(),
                CashRegisterId = register.CashRegisterId,
                CashierUserRef = f.core.Actor.Scope.UserId,
                Status = "Active",
                OpenedAt = DateTime.UtcNow
            };
            f.Db.CashRegisters.Add(register);
            f.Db.CashShifts.Add(shift);
            f.Db.PaymentMethods.Add(new PaymentMethod
            {
                MethodCode = "Cash",
                IsEnabled = true
            });
            f.Db.PaymentMethods.Add(new PaymentMethod
            {
                MethodCode = "BankTransfer",
                IsEnabled = true
            });
            await f.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Voucher (VoucherId, NormalizedVoucherCode, DiscountType, DiscountValue, StartAt, IsActive, Version) VALUES ({Guid.NewGuid()}, 'SAVE', 'FixedAmount', {10m}, {DateTime.UtcNow.AddDays(-1)}, 1, X'0000000000000000')");
            await f.Db.SaveChangesAsync();
            f.Request.PrimarySessionId = first.TableSessionId;
            f.Request.TableSessionIds = [second.TableSessionId, first.TableSessionId];
            f.Request.CashShiftId = shift.CashShiftId;
            var bills = new BillRepository(f.Db);
            var groups = new JointBillRepository(f.Db);
            var checks = new BillCheckoutRepository(f.Db);
            var payments = new PaymentRepository(f.Db);
            var shifts = new CashShiftRepository(f.Db);
            var registers = new CashRegisterRepository(f.Db);
            var roles = Options.Create(new CashRegisterAccessSettings
            {
                CashierRoleIds = ["cashier"]
            });
            var work = new UnitOfWork<BillingDbContext>(f.Db);
            var guard = new JointBillEditAccess(groups, f.core.Actor, shifts, roles);
            f.BillService = new BillService(bills, new TaxFeePolicyRepository(f.Db), work, f.core.Actor, f,
                roles, Options.Create(f.core.Settings), TimeProvider.System, f.core.Customers,
                new BillAdjustmentRepository(f.Db), guard);
            f.Vouchers = new VoucherService(new VoucherRepository(f.Db), new VoucherRedemptionRepository(f.Db),
                new BillAdjustmentRepository(f.Db), bills, work, TimeProvider.System, guard);
            f.PayOs = new PayOsPaymentService(payments, bills, checks, shifts, registers,
                new PaymentMethodRepository(f.Db), new PaymentWebhookRepository(f.Db), work, f.core.Actor, f.BillService,
                f, f.Provider, roles, Options.Create(new PayOsSettings
                {
                    Enabled = true
                }), TimeProvider.System,
                new TestPaymentReviewClient(), f.Closure);
            f.Cash = new PaymentService(payments, bills, checks, shifts, registers,
                new CashMovementRepository(f.Db), work, f.core.Actor, f.BillService, f, roles,
                Options.Create(new CashPaymentSettings
                {
                    MethodCode = "Cash"
                }), TimeProvider.System,
                payOs: f.PayOs, methods: new PaymentMethodRepository(f.Db), closure: f.Closure);
            f.SplitPayments = new PaymentCollectionPaymentService(new PaymentCollectionRepository(f.Db), bills,
                payments, checks, shifts, registers, new PaymentMethodRepository(f.Db), new CashMovementRepository(f.Db),
                work, f.core.Actor, f.BillService, f.Provider, Options.Create(new CashPaymentSettings { MethodCode = "Cash" }),
                Options.Create(new PayOsSettings { Enabled = true }), TimeProvider.System, closure: f.Closure);
            f.Service = new JointBillService(groups, bills, checks, payments, shifts,
                new TaxFeePolicyRepository(f.Db), new VoucherRepository(f.Db), work, f.core.Actor,
                f, f, f.core.Customers, f.Remote, f.PayOs, roles, Options.Create(f.core.Settings), TimeProvider.System,
                new PaymentCollectionRepository(f.Db));
            return f;
        }

        public void FailCustomerCancellation(bool enabled)
        {
            core.Customers.OnCancel = enabled
                ? () => throw new BillingException(503, "Customer service unavailable.") : null;
        }

        public async Task<JointBillResult> Preview()
        {
            var value = await Service.Preview(Restaurant, Request, default);
            Request.PreviewToken = value.Preview.PreviewToken;
            return value;
        }

        public async Task<JointBillResult> CreateBill()
        {
            await Preview();
            return await Service.Create(Restaurant, Id, Request, default);
        }

        public Task<(PayOsPaymentDTO Payment, bool Created)> CreateQr()
        {
            return PayOs.Create(Id, Guid.NewGuid().ToString(), new CreatePayOsPaymentDTO
            {
                CheckoutId = Id,
                CashShiftId = Request.CashShiftId
            }, default);
        }

        public Task<BillSourceDTO> GetBySessionAsync(Guid sessionId, CancellationToken ct)
        {
            return Task.FromResult(Sources[sessionId]);
        }

        public Task<IReadOnlyDictionary<Guid, BillingSessionDisplayDTO>> GetByIdsAsync(Guid restaurantId,
            IReadOnlyList<Guid> sessionIds, CancellationToken ct)
        {
            IReadOnlyDictionary<Guid, BillingSessionDisplayDTO> values = sessionIds.ToDictionary(id => id, id =>
                new BillingSessionDisplayDTO(id, Restaurant, 2, DateTimeOffset.UtcNow,
                    [new BillingTableDisplayDTO(TableIds[id],
                        id == Request.PrimarySessionId ? "T06" : "T03", Guid.NewGuid(), "Hall")]));
            return Task.FromResult(values);
        }

        public Task VerifyAsync(Guid sessionId, string guestToken, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public Task<BillCheckoutDTO> BeginAsync(Guid sessionId, Guid id, string guestToken, CancellationToken ct)
        {
            throw new NotSupportedException();
        }

        public Task ReleaseAsync(Guid sessionId, Guid id, CancellationToken ct)
        {
            throw new NotSupportedException();
        }

        public Task BindAsync(Guid sessionId, Guid id, Guid billId, string hash, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return core.DisposeAsync();
        }
    }

    internal sealed class Remote : IJointCheckoutSourceClient
    {
        public int Freezes { get; private set; }
        public bool FailFreeze { get; set; }
        public bool FailRelease { get; set; }

        public Task FreezeAsync(JointCheckoutCommand command, CancellationToken ct)
        {
            Freezes++;
            if (FailFreeze)
            {
                throw new BillingException(503, "Reply lost.");
            }

            return Task.CompletedTask;
        }

        public Task ReleaseAsync(JointCheckoutCommand command, CancellationToken ct)
        {
            if (FailRelease)
            {
                throw new BillingException(503, "Reply lost.");
            }

            return Task.CompletedTask;
        }

        public Task BindAsync(JointCheckoutCommand command, CancellationToken ct)
        {
            return Task.CompletedTask;
        }
    }
}

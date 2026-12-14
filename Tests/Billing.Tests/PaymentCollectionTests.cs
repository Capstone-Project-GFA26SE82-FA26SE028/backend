using System.Text.Json;
using Billing.BLL.Implements;
using Billing.BLL.Interfaces;
using Billing.Common.Settings;
using Microsoft.Extensions.Options;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Implements;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.UnitOfWorks;

namespace Billing.Tests;

public sealed class PaymentCollectionTests
{
    [Fact]
    public void PortionAllocationPreservesEveryDongIncludingTaxAndRounding()
    {
        var bill = new Bill
        {
            SubTotal = 100m,
            DiscountAmount = 10m,
            VatAmount = 9m,
            ServiceAmount = 5m,
            TotalAmount = 103m
        };
        var line = new BillLine
        {
            BillLineId = Guid.NewGuid(),
            Quantity = 3,
            UnitPriceSnapshot = 100m / 3m,
            DiscountAllocated = 10m,
            VatAllocated = 9m,
            ServiceAllocated = 5m
        };
        // Use an exact unit price while retaining a total which needs VND allocation.
        line.UnitPriceSnapshot = 33m;
        bill.SubTotal = 99m;
        bill.BillLines.Add(line);
        var portions = Enumerable.Range(0, 3).Select(index => CollectionAllocation.Portion(bill, line, index, 1)).ToArray();
        var total = CollectionAllocation.Sum(portions);
        Assert.Equal(103m, total.TotalAmount);
        Assert.Equal(99m, total.SubTotal);
        Assert.Equal(10m, total.DiscountAmount);
        Assert.Equal(9m, total.VatAmount);
        Assert.Equal(5m, total.ServiceAmount);
        Assert.Throws<BillingException>(() => CollectionAllocation.Portion(bill, line, 2, 2));
    }

    [Fact]
    public async Task DraftIsIdempotentReservesTheBillAndCanBeCancelledWithoutChangingItsOrderOrMoney()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create();
        var service = Make(fixture);
        var request = new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            BillIds = [fixture.Bill.BillId]
        };
        var key = Guid.NewGuid().ToString();
        var preview = await service.Preview(fixture.Bill.RestaurantId, request, default);
        Assert.Equal(fixture.Bill.TotalAmount, preview.Amount.TotalAmount);
        Assert.Equal(0, Assert.Single(preview.Bills).RemainingAfter);

        var created = await service.Create(fixture.Bill.RestaurantId, key, request, default);
        var repeated = await service.Create(fixture.Bill.RestaurantId, key, request, default);
        Assert.Equal(created.PaymentCollectionId, repeated.PaymentCollectionId);
        Assert.Single(await fixture.Db.Set<PaymentCollection>().ToListAsync());
        var conflict = await Assert.ThrowsAsync<BillingException>(() =>
            service.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(), request, default));
        Assert.Equal(409, conflict.StatusCode);
        Assert.Empty(await fixture.Db.Payments.ToListAsync());
        Assert.Equal("Unpaid", (await fixture.Db.Bills.SingleAsync()).Status);

        var cancelled = await service.Cancel(fixture.Bill.RestaurantId, created.PaymentCollectionId, default);
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal("Cancelled", (await service.Cancel(fixture.Bill.RestaurantId, created.PaymentCollectionId, default)).Status);
        Assert.Equal(fixture.Bill.TotalAmount, (await service.Preview(fixture.Bill.RestaurantId, request, default)).Amount.TotalAmount);
    }

    [Fact]
    public async Task PreviewRejectsOtherRestaurantAndClosedShift()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create();
        var service = Make(fixture);
        var request = new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            BillIds = [fixture.Bill.BillId]
        };
        var forbidden = await Assert.ThrowsAsync<BillingException>(() => service.Preview(Guid.NewGuid(), request, default));
        Assert.Equal(403, forbidden.StatusCode);

        var shift = await fixture.Db.CashShifts.SingleAsync();
        shift.Status = "Closed";
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() =>
            service.Preview(fixture.Bill.RestaurantId, request, default))).StatusCode);
    }

    [Fact]
    public async Task SponsoredPortionUsesBillSnapshotsAndCannotClaimAnotherBillsLine()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create();
        var service = Make(fixture);
        var bill = await fixture.Db.Bills.Include(value => value.BillLines).SingleAsync();
        var line = Assert.Single(bill.BillLines);
        var request = new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            Items = [new SponsoredItemSelection
            {
                BillId = bill.BillId,
                BillLineId = line.BillLineId,
                Quantity = 1
            }]
        };
        var expected = CollectionAllocation.Portion(bill, line, 0, 1);
        var preview = await service.Preview(bill.RestaurantId, request, default);
        Assert.Equal(expected, preview.Amount);
        request.Items[0].BillLineId = Guid.NewGuid();
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => service.Preview(bill.RestaurantId, request, default))).StatusCode);
    }

    [Fact]
    public async Task ActiveQrStaleSourceAndInvalidKeyNeverCreateACollection()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create();
        var service = Make(fixture);
        var request = new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            BillIds = [fixture.Bill.BillId]
        };
        var invalidKey = await Assert.ThrowsAsync<BillingException>(() =>
            service.Create(fixture.Bill.RestaurantId, "not-a-key", request, default));
        Assert.Equal(400, invalidKey.StatusCode);

        fixture.Core.Source.Value.Items[0].Quantity++;
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() =>
            service.Preview(fixture.Bill.RestaurantId, request, default))).StatusCode);
        fixture.Core.Source.Value.Items[0].Quantity--;

        fixture.Db.PaymentMethods.Add(new PaymentMethod
        {
            MethodCode = "PayOS",
            IsEnabled = true
        });
        fixture.Db.Payments.Add(new Payment
        {
            PaymentId = Guid.NewGuid(),
            BillId = fixture.Bill.BillId,
            CashShiftId = fixture.ShiftId,
            MethodCode = "PayOS",
            Status = "Pending",
            Amount = fixture.Bill.TotalAmount,
            IdempotencyKey = "test-existing-qr"
        });
        await fixture.Db.SaveChangesAsync();
        var qrConflict = await Assert.ThrowsAsync<BillingException>(() =>
            service.Preview(fixture.Bill.RestaurantId, request, default));
        Assert.Equal(409, qrConflict.StatusCode);
        Assert.Empty(await fixture.Db.Set<PaymentCollection>().ToListAsync());
        Assert.Equal("Unpaid", (await fixture.Db.Bills.SingleAsync()).Status);
    }

    [Fact]
    public async Task GroupAndSponsorKeepAmountsAndItemsOnTheirOriginalBills()
    {
        await using var fixture = await CollectionPaymentTests.Create();
        var firstSource = fixture.Core.Source.Value;
        var secondSource = JsonSerializer.Deserialize<BillSourceDTO>(JsonSerializer.Serialize(firstSource))!;
        secondSource.TableSessionId = Guid.NewGuid();
        secondSource.Items[0].OrderItemId = Guid.NewGuid();
        secondSource.Items[0].OriginalTableId = Guid.NewGuid();
        secondSource.Items[0].Item.OrderId = Guid.NewGuid();
        var source = new MultipleBillSources(firstSource, secondSource);
        var billService = new BillService(new BillRepository(fixture.Db), new TaxFeePolicyRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, source,
            Options.Create(new CashRegisterAccessSettings
            {
                CashierRoleIds = ["cashier"],
                ManagerRoleIds = ["manager"]
            }), Options.Create(fixture.Core.Settings), TimeProvider.System);
        var second = await billService.Create(secondSource.TableSessionId, default);
        var shift = await fixture.Db.CashShifts.SingleAsync();
        fixture.Db.BillCheckouts.Add(new BillCheckout
        {
            CheckoutId = Guid.NewGuid(),
            BillId = second.BillId,
            TableSessionRef = secondSource.TableSessionId,
            SourceHash = second.Items[0].Item.SourceFingerprint,
            Status = "Presented",
            CashRegisterId = shift.CashRegisterId,
            SubmittedAt = DateTime.UtcNow,
            PreparedAt = DateTime.UtcNow,
            PresentedAt = DateTime.UtcNow,
            PreparedByRef = shift.CashierUserRef,
            CreatedAt = DateTime.UtcNow
        });
        await fixture.Db.SaveChangesAsync();
        var service = new PaymentCollectionService(new PaymentCollectionRepository(fixture.Db), new BillRepository(fixture.Db),
            new PaymentRepository(fixture.Db), new CashShiftRepository(fixture.Db), new UnitOfWork<BillingDbContext>(fixture.Db),
            fixture.Core.Actor, billService, TimeProvider.System);
        var groupRequest = new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            BillIds = [fixture.Bill.BillId, second.BillId]
        };
        var group = await service.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(), groupRequest, default);
        Assert.Equal(fixture.Bill.TotalAmount + second.TotalAmount, group.Preview.Amount.TotalAmount);
        Assert.Equal(2, group.Preview.Bills.Count);
        await service.Cancel(fixture.Bill.RestaurantId, group.PaymentCollectionId, default);

        var sourceLine = await fixture.Db.BillLines.SingleAsync(line => line.BillId == second.BillId);
        var sponsorship = await service.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(),
            new PaymentCollectionRequest
            {
                CashShiftId = fixture.ShiftId,
                PayerBillId = fixture.Bill.BillId,
                Items =
                [
                    new SponsoredItemSelection
                    {
                        BillId = second.BillId,
                        BillLineId = sourceLine.BillLineId,
                        Quantity = 1
                    }
                ]
            }, default);
        Assert.Equal(fixture.Bill.BillId, sponsorship.Preview.PayerBillId);
        Assert.Equal(group.Preview.Amount, sponsorship.Preview.Amount);
        Assert.Equal(second.BillId, (await fixture.Db.BillLines.SingleAsync(line => line.BillLineId == sourceLine.BillLineId)).BillId);
        Assert.All(await fixture.Db.Bills.ToListAsync(), bill => Assert.Equal("Unpaid", bill.Status));
        Assert.Empty(await fixture.Db.Payments.ToListAsync());
        var cashier = CollectionPaymentTests.Make(fixture, new PayOsPaymentServiceTests.FakeProvider(), billService);
        var paid = await cashier.PayCash(fixture.Bill.RestaurantId, sponsorship.PaymentCollectionId,
            Guid.NewGuid().ToString(), new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId,
                CashReceived = 1000
            }, default);
        Assert.Equal("Paid", paid.Status);
        Assert.Equal(group.Preview.Amount.TotalAmount, paid.CollectedAmount);
        Assert.Equal(2, await fixture.Db.Payments.CountAsync());
        Assert.All(await fixture.Db.Bills.ToListAsync(), bill => Assert.Equal("Paid", bill.Status));
        Assert.All(await fixture.Db.BillCheckouts.ToListAsync(), checkout => Assert.Null(checkout.ReleasedAt));
    }

    [Fact]
    public async Task FollowingShiftCanInspectAndCancelAnUnpaidDraft()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create();
        var service = Make(fixture);
        var draft = await service.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(),
            new PaymentCollectionRequest
            {
                CashShiftId = fixture.ShiftId,
                BillIds = [fixture.Bill.BillId]
            }, default);
        var old = await fixture.Db.CashShifts.SingleAsync();
        old.Status = "Closed";
        old.ClosedAt = DateTime.UtcNow;
        fixture.Db.CashShifts.Add(new CashShift
        {
            CashShiftId = Guid.NewGuid(),
            CashRegisterId = old.CashRegisterId,
            CashierUserRef = old.CashierUserRef,
            Status = "Active",
            OpenedAt = DateTime.UtcNow
        });
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(draft.PaymentCollectionId,
            (await service.GetById(fixture.Bill.RestaurantId, draft.PaymentCollectionId, default)).PaymentCollectionId);
        Assert.Equal("Cancelled",
            (await service.Cancel(fixture.Bill.RestaurantId, draft.PaymentCollectionId, default)).Status);
        Assert.Empty(await fixture.Db.Payments.ToListAsync());
    }

    [Fact]
    public async Task GetByBillReturnsActiveCollectionsAndAllocatedQuantities()
    {
        await using var fixture = await CashPaymentServiceTests.Fixture.Create();
        var line = await fixture.Db.BillLines.SingleAsync();

        var service = Make(fixture);
        var draft = await service.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(),
            new PaymentCollectionRequest
            {
                CashShiftId = fixture.ShiftId,
                Items = [new SponsoredItemSelection { BillId = fixture.Bill.BillId, BillLineId = line.BillLineId, Quantity = 1 }]
            }, default);

        var summary = await service.GetByBill(fixture.Bill.RestaurantId, fixture.Bill.BillId, default);
        Assert.Single(summary.Collections);
        Assert.Equal(draft.PaymentCollectionId, summary.Collections[0].PaymentCollectionId);
        var allocation = Assert.Single(summary.Allocations);
        Assert.Equal(line.BillLineId, allocation.BillLineId);
        Assert.Equal(1m, allocation.AllocatedQuantity);
    }

    private sealed class MultipleBillSources(params BillSourceDTO[] values) : IBillSourceClient
    {
        public Task<BillSourceDTO> GetBySessionAsync(Guid sessionId, CancellationToken ct)
        {
            return Task.FromResult(values.Single(value => value.TableSessionId == sessionId));
        }
    }

    private static PaymentCollectionService Make(CashPaymentServiceTests.Fixture fixture)
    {
        return new PaymentCollectionService(new PaymentCollectionRepository(fixture.Db), new BillRepository(fixture.Db),
            new PaymentRepository(fixture.Db), new CashShiftRepository(fixture.Db), new UnitOfWork<BillingDbContext>(fixture.Db),
            fixture.Core.Actor, fixture.Core.Service, TimeProvider.System);
    }
}

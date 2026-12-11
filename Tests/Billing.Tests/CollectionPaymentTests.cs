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
using Shared.Persistence.UnitOfWorks;

namespace Billing.Tests;

public sealed class CollectionPaymentTests
{
    [Fact]
    public async Task CashPostsOnceReturnsChangeAndKeepsCheckoutOpenForWaiter()
    {
        await using var fixture = await Create();
        var service = Make(fixture, new PayOsPaymentServiceTests.FakeProvider());
        var draft = await Draft(fixture);
        var key = Guid.NewGuid().ToString();
        var request = new CollectionPaymentRequest
        {
            CashShiftId = fixture.ShiftId,
            CashReceived = 300
        };
        Assert.Equal("Paid", (await service.PayCash(fixture.Bill.RestaurantId, draft.PaymentCollectionId, key, request, default)).Status);
        var replay = await service.PayCash(fixture.Bill.RestaurantId, draft.PaymentCollectionId, key, request, default);
        Assert.Equal(68m, Assert.Single(replay.Attempts).ChangeAmount);
        Assert.Single(await fixture.Db.Payments.ToListAsync());
        Assert.Single(await fixture.Db.CashMovements.ToListAsync());
        var shiftPreview = await ShiftReportServiceTests.Make(fixture.Db, fixture.Core.Actor,
            collections: new PaymentCollectionRepository(fixture.Db)).Preview(fixture.ShiftId, default);
        Assert.True(shiftPreview.CanClose);
        Assert.Equal(232, shiftPreview.SaleTotal);
        Assert.Equal("Paid", (await fixture.Db.Bills.SingleAsync()).Status);
        Assert.Null((await fixture.Db.BillCheckouts.SingleAsync()).ReleasedAt);
        var sales = await Sales(fixture);
        Assert.DoesNotContain(sales.Warnings, warning => warning.Code == "MissingOrderSnapshot");

        var verification = new PaymentSettlementService(new BillRepository(fixture.Db), new BillCheckoutRepository(fixture.Db),
            new PaymentRepository(fixture.Db), new UnitOfWork<BillingDbContext>(fixture.Db),
            Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }));
        Assert.Equal(fixture.CheckoutId, await verification.GetVerifiedCheckout(fixture.Bill.RestaurantId,
            fixture.Core.Source.Value.TableSessionId, default));
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() =>
            service.PayCash(fixture.Bill.RestaurantId, draft.PaymentCollectionId, Guid.NewGuid().ToString(), request, default))).StatusCode);
    }

    [Fact]
    public async Task QrRequiresProviderQueryBeforeWebhookCanSettleAndBlocksCash()
    {
        await using var fixture = await Create();
        var provider = new PayOsPaymentServiceTests.FakeProvider();
        provider.OmitLinkDetailsOnGet = true;
        var service = Make(fixture, provider);
        var draft = await Draft(fixture);
        var key = Guid.NewGuid().ToString();
        var body = new CollectionPaymentRequest
        {
            CashShiftId = fixture.ShiftId
        };
        var pending = await service.CreatePayOs(fixture.Bill.RestaurantId, draft.PaymentCollectionId, key, body, default);
        Assert.Equal("Pending", Assert.Single(pending.Attempts).Status);
        Assert.Equal("real-provider-test-qr", Assert.Single(pending.Attempts).QrCode);
        Assert.Equal("https://pay.example/link", Assert.Single(pending.Attempts).CheckoutUrl);
        var shiftReport = ShiftReportServiceTests.Make(fixture.Db, fixture.Core.Actor,
            collections: new PaymentCollectionRepository(fixture.Db));
        Assert.Contains((await shiftReport.Preview(fixture.ShiftId, default)).Blockers, blocker => blocker.Code == "UnresolvedCollection");
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() =>
            service.PayCash(fixture.Bill.RestaurantId, draft.PaymentCollectionId, Guid.NewGuid().ToString(),
                new CollectionPaymentRequest
                {
                    CashShiftId = fixture.ShiftId,
                    CashReceived = 300
                }, default))).StatusCode);
        provider.Webhook = new PayOsWebhookDTO(provider.Value!.OrderCode, 232, "BANK-001", provider.Value.LinkId,
            "VND", "00", "hash", "event");
        Assert.True(await service.ProcessWebhook("signed-test-event", default));
        Assert.Empty(await fixture.Db.Payments.ToListAsync());
        provider.Settle(232);
        Assert.True(await service.ProcessWebhook("signed-test-event", default));
        Assert.True(await service.ProcessWebhook("signed-test-event", default));
        Assert.Single(await fixture.Db.Payments.ToListAsync());
        Assert.Empty(await fixture.Db.CashMovements.ToListAsync());
        var replay = await service.CreatePayOs(fixture.Bill.RestaurantId, draft.PaymentCollectionId, key, body, default);
        Assert.Equal("Paid", replay.Status);
        Assert.Equal(1, provider.CreateCalls);
        var reconciledShift = await shiftReport.Preview(fixture.ShiftId, default);
        Assert.True(reconciledShift.CanClose);
        Assert.Equal(232, reconciledShift.BankTransferTotal);
        Assert.Null((await fixture.Db.BillCheckouts.SingleAsync()).ReleasedAt);
    }

    [Fact]
    public async Task UncertainCreateReusesOrderCodeAndVerifiedZeroCancellationPermitsCash()
    {
        await using var fixture = await Create();
        var provider = new PayOsPaymentServiceTests.FakeProvider
        {
            Offline = true
        };
        var service = Make(fixture, provider);
        var draft = await Draft(fixture);
        var key = Guid.NewGuid().ToString();
        var request = new CollectionPaymentRequest
        {
            CashShiftId = fixture.ShiftId
        };
        var unknown = await service.CreatePayOs(fixture.Bill.RestaurantId, draft.PaymentCollectionId, key, request, default);
        Assert.Equal("Unknown", Assert.Single(unknown.Attempts).Status);
        var code = (await fixture.Db.Set<PaymentCollectionAttempt>().SingleAsync()).ProviderOrderCode;
        provider.Offline = false;
        var recovered = await service.CreatePayOs(fixture.Bill.RestaurantId, draft.PaymentCollectionId, key, request, default);
        Assert.Equal("Pending", Assert.Single(recovered.Attempts).Status);
        Assert.Equal(code, provider.Value!.OrderCode);
        await service.Reconcile(fixture.Bill.RestaurantId, draft.PaymentCollectionId, true, default);
        var result = await service.PayCash(fixture.Bill.RestaurantId, draft.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId,
                CashReceived = 300
            }, default);
        Assert.Equal("Paid", result.Status);
        Assert.Equal(2, result.Attempts.Count);
        Assert.Single(await fixture.Db.Payments.ToListAsync());
    }

    [Fact]
    public async Task SponsoredPartialThenRemainingBillAreCollectedWithoutDuplicatingRevenue()
    {
        await using var fixture = await Create(quantity: 2);
        var draftService = new PaymentCollectionService(new PaymentCollectionRepository(fixture.Db),
            new BillRepository(fixture.Db), new PaymentRepository(fixture.Db), new CashShiftRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, fixture.Core.Service, TimeProvider.System);
        var line = await fixture.Db.BillLines.SingleAsync();
        var first = await draftService.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(), new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            Items =
            [
                new SponsoredItemSelection
                {
                    BillId = fixture.Bill.BillId,
                    BillLineId = line.BillLineId,
                    Quantity = 1
                }
            ]
        }, default);
        var service = Make(fixture, new PayOsPaymentServiceTests.FakeProvider());
        await service.PayCash(fixture.Bill.RestaurantId, first.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId,
                CashReceived = 1000
            }, default);
        var partial = await fixture.Core.Service.GetById(fixture.Bill.BillId, default);
        Assert.Equal("Unpaid", partial.Status);
        Assert.Equal(first.Preview.Amount.TotalAmount, partial.AmountPaid);
        Assert.Equal(fixture.Bill.TotalAmount - partial.AmountPaid, partial.RemainingAmount);
        var partialReport = await Sales(fixture);
        Assert.Equal(0, partialReport.Totals.PaidOrders.Count);
        Assert.Equal(first.Preview.Amount.TotalAmount, partialReport.Totals.Collections.Amount);
        var remaining = await Draft(fixture);
        Assert.Equal(partial.RemainingAmount, remaining.Preview.Amount.TotalAmount);
        await service.PayCash(fixture.Bill.RestaurantId, remaining.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId,
                CashReceived = 1000
            }, default);
        Assert.Equal(2, await fixture.Db.Payments.CountAsync());
        Assert.Equal(fixture.Bill.TotalAmount, (await fixture.Db.Payments.ToListAsync()).Sum(payment => payment.Amount));

        var result = await Sales(fixture);
        Assert.Equal(1, result.Totals.PaidOrders.Count);
        Assert.Equal(fixture.Bill.TotalAmount, result.Totals.Collections.Amount);
        Assert.Equal(fixture.Bill.SubTotal - fixture.Bill.DiscountAmount, result.Totals.DishRevenue.Amount);
        Assert.Equal(fixture.Bill.VatAmount, result.Totals.Vat.Amount);
        Assert.Equal(fixture.Bill.ServiceAmount, result.Totals.ServiceFees.Amount);

        var dishes = await Dishes(fixture);
        Assert.DoesNotContain(dishes.Warnings, warning => warning.Code == "DuplicateDishSource");
        Assert.True(dishes.QuantityComplete);
        var dish = Assert.Single(dishes.Items);
        Assert.Equal(2m, dish.Quantity.KnownQuantity);
        Assert.Equal(2m, dish.Quantity.Quantity);
        Assert.Equal(fixture.Bill.SubTotal - fixture.Bill.DiscountAmount, dish.NetSales.Amount);
    }

    [Fact]
    public async Task MultiOrderBillPaidAcrossTwoCollectionsCountsAllOrdersOnlyWhenFullyPaid()
    {
        await using var fixture = await Create();
        var secondOrderId = Guid.NewGuid();
        var secondSourceItem = new BillSourceLineDTO
        {
            OrderItemId = Guid.NewGuid(),
            OriginalTableId = fixture.Core.Source.Value.Items[0].OriginalTableId,
            Quantity = 1,
            CogsSnapshot = 40m,
            Item = new BillItemSnapshot
            {
                OrderId = secondOrderId,
                ItemId = Guid.NewGuid(),
                Name = "Tra dao",
                Status = "Served",
                BaseUnitPrice = 100m,
                Options = []
            }
        };
        fixture.Core.Source.Value.Items.Add(secondSourceItem);
        var secondSessionId = Guid.NewGuid();
        fixture.Core.Source.Value.TableSessionId = secondSessionId;
        var multiBill = await fixture.Core.Service.Create(secondSessionId, default);
        var shift = await fixture.Db.CashShifts.SingleAsync();
        fixture.Db.BillCheckouts.Add(new BillCheckout
        {
            CheckoutId = Guid.NewGuid(),
            BillId = multiBill.BillId,
            TableSessionRef = secondSessionId,
            SourceHash = multiBill.Items[0].Item.SourceFingerprint,
            Status = "Presented",
            CashRegisterId = shift.CashRegisterId,
            SubmittedAt = DateTime.UtcNow,
            PreparedAt = DateTime.UtcNow,
            PresentedAt = DateTime.UtcNow,
            PreparedByRef = shift.CashierUserRef,
            CreatedAt = DateTime.UtcNow
        });
        await fixture.Db.SaveChangesAsync();

        var draftService = new PaymentCollectionService(new PaymentCollectionRepository(fixture.Db),
            new BillRepository(fixture.Db), new PaymentRepository(fixture.Db), new CashShiftRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, fixture.Core.Service, TimeProvider.System);
        var lines = await fixture.Db.BillLines.Where(value => value.BillId == multiBill.BillId).ToListAsync();
        var firstLine = lines.Single(value => value.OrderItemRef == secondSourceItem.OrderItemId);
        var firstDraft = await draftService.Create(multiBill.RestaurantId, Guid.NewGuid().ToString(), new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            Items =
            [
                new SponsoredItemSelection
                {
                    BillId = multiBill.BillId,
                    BillLineId = firstLine.BillLineId,
                    Quantity = 1
                }
            ]
        }, default);
        var paymentService = Make(fixture, new PayOsPaymentServiceTests.FakeProvider());
        await paymentService.PayCash(multiBill.RestaurantId, firstDraft.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId,
                CashReceived = 1000
            }, default);

        var partialSales = await Sales(fixture);
        Assert.Equal(0, partialSales.Totals.PaidOrders.Count);
        Assert.Equal(firstDraft.Preview.Amount.TotalAmount, partialSales.Totals.Collections.Amount);

        var remainingDraft = await draftService.Create(multiBill.RestaurantId, Guid.NewGuid().ToString(), new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            BillIds = [multiBill.BillId]
        }, default);
        await paymentService.PayCash(multiBill.RestaurantId, remainingDraft.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId,
                CashReceived = 1000
            }, default);

        var finalSales = await Sales(fixture);
        Assert.Equal(2, finalSales.Totals.PaidOrders.Count);
        Assert.Equal(multiBill.TotalAmount, finalSales.Totals.Collections.Amount);
        Assert.Equal(multiBill.SubTotal - multiBill.DiscountAmount, finalSales.Totals.DishRevenue.Amount);
        Assert.Equal(multiBill.VatAmount, finalSales.Totals.Vat.Amount);
        Assert.Equal(multiBill.ServiceAmount, finalSales.Totals.ServiceFees.Amount);
    }

    [Fact]
    public async Task GroupedPayOsCollectionAcrossTwoBillsSettlesBothAllowsShiftCloseAndReportsAccurately()
    {
        await using var fixture = await Create();
        var firstSource = fixture.Core.Source.Value;
        var secondSource = JsonSerializer.Deserialize<BillSourceDTO>(JsonSerializer.Serialize(firstSource))!;
        secondSource.TableSessionId = Guid.NewGuid();
        secondSource.Items[0].OrderItemId = Guid.NewGuid();
        secondSource.Items[0].OriginalTableId = Guid.NewGuid();
        secondSource.Items[0].Item.OrderId = Guid.NewGuid();
        var source = new MultiBillSource(firstSource, secondSource);
        var billService = new BillService(new BillRepository(fixture.Db), new TaxFeePolicyRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, source,
            Options.Create(new CashRegisterAccessSettings
            {
                CashierRoleIds = ["cashier"],
                ManagerRoleIds = ["manager"]
            }), Options.Create(fixture.Core.Settings), TimeProvider.System);
        var secondBill = await billService.Create(secondSource.TableSessionId, default);
        var shift = await fixture.Db.CashShifts.SingleAsync();
        fixture.Db.BillCheckouts.Add(new BillCheckout
        {
            CheckoutId = Guid.NewGuid(),
            BillId = secondBill.BillId,
            TableSessionRef = secondSource.TableSessionId,
            SourceHash = secondBill.Items[0].Item.SourceFingerprint,
            Status = "Presented",
            CashRegisterId = shift.CashRegisterId,
            SubmittedAt = DateTime.UtcNow,
            PreparedAt = DateTime.UtcNow,
            PresentedAt = DateTime.UtcNow,
            PreparedByRef = shift.CashierUserRef,
            CreatedAt = DateTime.UtcNow
        });
        await fixture.Db.SaveChangesAsync();

        var draftService = new PaymentCollectionService(new PaymentCollectionRepository(fixture.Db),
            new BillRepository(fixture.Db), new PaymentRepository(fixture.Db), new CashShiftRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, billService, TimeProvider.System);
        var grouped = await draftService.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(),
            new PaymentCollectionRequest
            {
                CashShiftId = fixture.ShiftId,
                BillIds = [fixture.Bill.BillId, secondBill.BillId]
            }, default);
        var expectedTotal = fixture.Bill.TotalAmount + secondBill.TotalAmount;
        var provider = new PayOsPaymentServiceTests.FakeProvider();
        var paymentService = Make(fixture, provider, billService);
        var pending = await paymentService.CreatePayOs(fixture.Bill.RestaurantId, grouped.PaymentCollectionId,
            Guid.NewGuid().ToString(), new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId
            }, default);
        Assert.Equal("Pending", Assert.Single(pending.Attempts).Status);

        provider.Settle((long)expectedTotal);
        provider.Webhook = new PayOsWebhookDTO(provider.Value!.OrderCode, (long)expectedTotal, "BANK-GRP-001",
            provider.Value.LinkId, "VND", "00", "hash", "event");
        Assert.True(await paymentService.ProcessWebhook("signed-group-event", default));
        Assert.Equal(2, await fixture.Db.Payments.CountAsync());
        Assert.All(await fixture.Db.Bills.ToListAsync(), bill => Assert.Equal("Paid", bill.Status));

        var shiftReportService = ShiftReportServiceTests.Make(fixture.Db, fixture.Core.Actor,
            collections: new PaymentCollectionRepository(fixture.Db));
        var preview = await shiftReportService.Preview(fixture.ShiftId, default);
        Assert.True(preview.CanClose);
        Assert.Equal(expectedTotal, preview.BankTransferTotal);
        var closed = await shiftReportService.Close(fixture.ShiftId, new CloseCashShiftDTO
        {
            ActualCash = preview.ExpectedCash,
            CashHandleOver = preview.ExpectedCash
        }, default);
        Assert.True(closed.Created);

        var sales = await Sales(fixture);
        Assert.DoesNotContain(sales.Warnings, warning => warning.Code == "UnverifiedCollection");
        Assert.Equal(2, sales.Totals.PaidOrders.Count);
        Assert.Equal(expectedTotal, sales.Totals.Collections.Amount);
    }

    [Fact]
    public async Task CancelRaceWhenCustomerPaysSimultaneouslyRecoversAndSettlesCollection()
    {
        await using var fixture = await Create();
        var provider = new CancelRaceProvider();
        var service = Make(fixture, provider);
        var draft = await Draft(fixture);
        await service.CreatePayOs(fixture.Bill.RestaurantId, draft.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId
            }, default);

        var result = await service.Reconcile(fixture.Bill.RestaurantId, draft.PaymentCollectionId, true, default);
        Assert.Equal("Paid", result.Status);
        Assert.Equal("Paid", Assert.Single(result.Attempts).Status);
        Assert.Single(await fixture.Db.Payments.ToListAsync());
        Assert.Equal("Paid", (await fixture.Db.Bills.SingleAsync()).Status);
    }

    [Fact]
    public async Task UnverifiedCancelledAttemptStillBlocksShiftClose()
    {
        await using var fixture = await Create();
        var provider = new PayOsPaymentServiceTests.FakeProvider();
        var service = Make(fixture, provider);
        var draft = await Draft(fixture);
        await service.CreatePayOs(fixture.Bill.RestaurantId, draft.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId
            }, default);
        var attempt = await fixture.Db.Set<PaymentCollectionAttempt>().SingleAsync();
        attempt.Status = "Cancelled";
        attempt.VerificationSource = null;
        await fixture.Db.SaveChangesAsync();

        var preview = await ShiftReportServiceTests.Make(fixture.Db, fixture.Core.Actor,
            collections: new PaymentCollectionRepository(fixture.Db)).Preview(fixture.ShiftId, default);
        Assert.False(preview.CanClose);
        Assert.Contains(preview.Blockers, blocker => blocker.Code == "UnresolvedCollection");
    }

    private static async Task<RestaurantDishReportDTO> Dishes(CashPaymentServiceTests.Fixture fixture)
    {
        fixture.Db.ChangeTracker.Clear();
        var item = fixture.Core.Source.Value.Items.Single();
        var itemsClient = new TestDishItemsClient(new Dictionary<Guid, ReportOrderSnapshotDTO>
        {
            [item.Item.OrderId] = new ReportOrderSnapshotDTO(item.Item.OrderId, "DineIn", "Served",
                [new ReportOrderItemDTO(item.OrderItemId, item.Item.ItemId, item.Item.Name, item.Item.BaseUnitPrice,
                    item.Quantity, 0, "Served", item.Item.Options, item.CogsSnapshot)])
        });
        var report = new RestaurantDishReportService(new RestaurantReportService(new ReportContext()),
            new RestaurantReportRepository(fixture.Db), itemsClient, Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }));
        return await report.GetDishes(fixture.Bill.RestaurantId, new ReportPeriodQueryDTO
        {
            From = DateTimeOffset.UtcNow.AddDays(-1).ToString("O"),
            To = DateTimeOffset.UtcNow.AddDays(1).ToString("O"),
            GroupBy = "day"
        }, new SalesReportFilterDTO(), null, default);
    }

    private sealed class TestDishItemsClient(IReadOnlyDictionary<Guid, ReportOrderSnapshotDTO> values) : IRestaurantReportItemsClient
    {
        public Task<IReadOnlyDictionary<Guid, ReportOrderSnapshotDTO>> GetItemsAsync(Guid restaurantId, Guid[] orderIds, CancellationToken ct)
        {
            return Task.FromResult(values);
        }
    }

    private sealed class MultiBillSource(params BillSourceDTO[] values) : IBillSourceClient
    {
        public Task<BillSourceDTO> GetBySessionAsync(Guid sessionId, CancellationToken ct)
        {
            return Task.FromResult(values.Single(value => value.TableSessionId == sessionId));
        }
    }

    private sealed class CancelRaceProvider : IPayOsClient
    {
        private PayOsProviderResult? _value;

        public bool IsConfigured => true;

        public void EnsureConfigured()
        {
        }

        public void EnsureCanCreate()
        {
        }

        public Task<PayOsProviderResult> CreateAsync(PayOsCreateCommand request, CancellationToken ct)
        {
            _value = new PayOsProviderResult(request.OrderCode, request.Amount, "PENDING", "link-race-001", 0, request.Amount, [],
                "https://pay.example/link", "qr-race-001");
            return Task.FromResult(_value);
        }

        public Task<PayOsProviderResult> GetAsync(long orderCode, CancellationToken ct)
        {
            return Task.FromResult(_value!);
        }

        public Task<PayOsProviderResult> CancelAsync(long orderCode, string reason, CancellationToken ct)
        {
            _value = _value! with
            {
                Status = "PAID",
                AmountPaid = _value.Amount,
                AmountRemaining = 0,
                Transactions = [new PayOsTransactionDTO("BANK-RACE-001", _value.Amount)]
            };
            throw new PayOsClientException("AlreadyPaid");
        }

        public PayOsWebhookDTO VerifyWebhook(string payload)
        {
            throw new BillingException(400, "Invalid test signature.");
        }
    }

    private static async Task<RestaurantSalesReportDTO> Sales(CashPaymentServiceTests.Fixture fixture)
    {
        fixture.Db.ChangeTracker.Clear();
        var report = new RestaurantSalesReportService(new RestaurantReportService(new ReportContext()),
            new RestaurantReportRepository(fixture.Db), Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }), new TestReportOrderClient());
        return await report.GetSales(fixture.Bill.RestaurantId, new ReportPeriodQueryDTO
        {
            From = DateTimeOffset.UtcNow.AddDays(-1).ToString("O"),
            To = DateTimeOffset.UtcNow.AddDays(1).ToString("O"),
            GroupBy = "day"
        }, default);
    }

    private sealed class ReportContext : IRestaurantReportContextClient
    {
        public Task<RestaurantReportContextDTO> GetAsync(Guid restaurantId, CancellationToken ct)
        {
            return Task.FromResult(new RestaurantReportContextDTO(restaurantId, "Asia/Ho_Chi_Minh"));
        }
    }

    [Fact]
    public async Task UnverifiedProviderAmountsRequireReviewAndNeverMarkTheBillPaid()
    {
        await using var fixture = await Create();
        var provider = new PayOsPaymentServiceTests.FakeProvider();
        var service = Make(fixture, provider);
        var draft = await Draft(fixture);
        await service.CreatePayOs(fixture.Bill.RestaurantId, draft.PaymentCollectionId, Guid.NewGuid().ToString(),
            new CollectionPaymentRequest
            {
                CashShiftId = fixture.ShiftId
            }, default);
        provider.Settle(233);
        var result = await service.Reconcile(fixture.Bill.RestaurantId, draft.PaymentCollectionId, false, default);
        Assert.Equal("ReviewRequired", Assert.Single(result.Attempts).Status);
        Assert.Equal("Draft", result.Status);
        Assert.Empty(await fixture.Db.Payments.ToListAsync());
        Assert.Equal("Unpaid", (await fixture.Db.Bills.SingleAsync()).Status);
        Assert.False((await ShiftReportServiceTests.Make(fixture.Db, fixture.Core.Actor,
            collections: new PaymentCollectionRepository(fixture.Db)).Preview(fixture.ShiftId, default)).CanClose);
    }

    internal static PaymentCollectionPaymentService Make(CashPaymentServiceTests.Fixture fixture,
        IPayOsClient provider, IBillService? billService = null)
    {
        return new PaymentCollectionPaymentService(new PaymentCollectionRepository(fixture.Db),
            new BillRepository(fixture.Db), new PaymentRepository(fixture.Db), new BillCheckoutRepository(fixture.Db),
            new CashShiftRepository(fixture.Db), new CashRegisterRepository(fixture.Db),
            new PaymentMethodRepository(fixture.Db), new CashMovementRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, billService ?? fixture.Core.Service, provider,
            Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }), Options.Create(new PayOsSettings
            {
                Enabled = true,
                LinkLifetimeMinutes = 15
            }), TimeProvider.System);
    }

    internal static async Task<CashPaymentServiceTests.Fixture> Create(int quantity = 1)
    {
        var fixture = await CashPaymentServiceTests.Fixture.Create(quantity: quantity);
        var bill = await fixture.Db.Bills.Include(value => value.BillLines).SingleAsync();
        var shift = await fixture.Db.CashShifts.SingleAsync();
        var checkout = await fixture.Db.BillCheckouts.SingleAsync();
        checkout.Status = "Presented";
        checkout.CashRegisterId = shift.CashRegisterId;
        checkout.PreparedAt = checkout.CreatedAt;
        checkout.PreparedByRef = shift.CashierUserRef;
        checkout.SubmittedAt = checkout.CreatedAt;
        checkout.PresentedAt = checkout.CreatedAt;
        fixture.Db.PaymentMethods.Add(new PaymentMethod
        {
            MethodCode = "BankTransfer",
            IsEnabled = true
        });
        await fixture.Db.SaveChangesAsync();
        return fixture;
    }

    internal static Task<PaymentCollectionResult> Draft(CashPaymentServiceTests.Fixture fixture)
    {
        var service = new PaymentCollectionService(new PaymentCollectionRepository(fixture.Db),
            new BillRepository(fixture.Db), new PaymentRepository(fixture.Db), new CashShiftRepository(fixture.Db),
            new UnitOfWork<BillingDbContext>(fixture.Db), fixture.Core.Actor, fixture.Core.Service, TimeProvider.System);
        return service.Create(fixture.Bill.RestaurantId, Guid.NewGuid().ToString(), new PaymentCollectionRequest
        {
            CashShiftId = fixture.ShiftId,
            BillIds = [fixture.Bill.BillId]
        }, default);
    }
}

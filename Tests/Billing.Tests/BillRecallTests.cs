using Billing.BLL.Implements;
using Billing.BLL.Interfaces;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Implements;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Persistence.UnitOfWorks;

namespace Billing.Tests;

public sealed class BillRecallTests
{
    [Fact]
    public async Task RecallAfterVerifiedZeroQrMovesToPreparedClearsPresentedAtAndBlocksCashUntilRepresented()
    {
        await using var fixture = await Fixture.Create();
        var originalLineIds = await fixture.Db.BillLines.AsNoTracking().Select(line => line.BillLineId).ToListAsync();
        var qr1 = await fixture.CreateQr();
        var cancelled = await fixture.PayOs.Cancel(qr1.PaymentId, default);
        Assert.True(cancelled.IsVerifiedZero);

        var recalled = await fixture.Recall();
        Assert.Equal("Prepared", recalled.CheckoutStatus);
        Assert.Null(recalled.PresentedAt);
        Assert.Equal(fixture.BillId, recalled.Bill.BillId);
        Assert.Equal(originalLineIds, recalled.Bill.Items.Select(item => item.BillLineId).ToList());
        Assert.Equal(1, fixture.Provider.CancelCalls);

        var stored = await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync();
        Assert.Equal("Prepared", stored.Status);
        Assert.Null(stored.PresentedAt);
        Assert.Equal(fixture.BillId, stored.BillId);

        // Retrying recall while already Prepared is idempotent.
        var retry = await fixture.Recall();
        Assert.Equal("Prepared", retry.CheckoutStatus);
        Assert.Null(retry.PresentedAt);

        // Cash payment and waiter cash handover must be rejected until a new bill is presented.
        var cashError = await Assert.ThrowsAsync<BillingException>(() => fixture.PayCash(300m));
        Assert.Equal(409, cashError.StatusCode);
        Assert.Equal("BillNotPresented", cashError.Code);

        var handoverError = await Assert.ThrowsAsync<BillingException>(() => fixture.ReportHandover(300m));
        Assert.Equal(409, handoverError.StatusCode);
        Assert.Equal("BillNotPresented", handoverError.Code);

        // Create a new VietQR, re-present, and then cash payment succeeds.
        var qr2 = await fixture.CreateQr();
        Assert.Equal(PayOsStates.Pending, qr2.Status);
        var represented = await fixture.PresentAtCounter();
        Assert.Equal("Presented", represented.CheckoutStatus);
        Assert.NotNull(represented.PresentedAt);

        var (paid, created) = await fixture.PayCash(300m);
        Assert.True(created);
        Assert.Equal(PaymentStatuses.Paid, paid.Status);
        Assert.Equal(PaymentStatuses.Paid, (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task PresentPreparedBillWithoutQr()
    {
        await using var fixture = await Fixture.Create(status: "Prepared");

        var represented = await fixture.PresentAtCounter();

        Assert.Equal("Presented", represented.CheckoutStatus);
        Assert.NotNull(represented.PresentedAt);
        Assert.Empty(await fixture.Db.Payments.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task RecallWithActiveQrAutoCancelsPayOsVerifiesZeroAndMovesToPrepared()
    {
        await using var fixture = await Fixture.Create();
        var qr = await fixture.CreateQr();
        Assert.Equal(PayOsStates.Pending, qr.Status);

        var recalled = await fixture.Recall();
        Assert.Equal("Prepared", recalled.CheckoutStatus);
        Assert.Null(recalled.PresentedAt);
        Assert.Equal(1, fixture.Provider.CancelCalls);

        var payOsAfter = await fixture.PayOs.GetById(qr.PaymentId, default);
        Assert.True(payOsAfter.IsVerifiedZero);
        Assert.Equal("Cancelled", payOsAfter.Status);

        var cashError = await Assert.ThrowsAsync<BillingException>(() => fixture.PayCash(300m));
        Assert.Equal(409, cashError.StatusCode);
        Assert.Equal("BillNotPresented", cashError.Code);
    }

    [Fact]
    public async Task RecallInPreparedStateAlsoCancelsOldQrVerifiesZeroAndAllowsIssuingNewQr()
    {
        await using var fixture = await Fixture.Create(status: "Prepared");
        var qr1 = await fixture.CreateQr();
        Assert.Equal(PayOsStates.Pending, qr1.Status);

        var recalled = await fixture.Recall();
        Assert.Equal("Prepared", recalled.CheckoutStatus);
        Assert.Null(recalled.PresentedAt);
        Assert.Equal(1, fixture.Provider.CancelCalls);

        var qr1After = await fixture.PayOs.GetById(qr1.PaymentId, default);
        Assert.True(qr1After.IsVerifiedZero);
        Assert.Equal("Cancelled", qr1After.Status);

        var qr2 = await fixture.CreateQr();
        Assert.NotEqual(qr1.PaymentId, qr2.PaymentId);
        Assert.Equal(PayOsStates.Pending, qr2.Status);

        var represented = await fixture.PresentAtCounter();
        Assert.Equal("Presented", represented.CheckoutStatus);
        Assert.NotNull(represented.PresentedAt);
    }

    [Fact]
    public async Task RecallInPreparedStateReturnsAlreadyPaidWhenPayOsReceivedPayment()
    {
        await using var fixture = await Fixture.Create(status: "Prepared");
        await fixture.CreateQr();
        fixture.Provider.SettleAndRejectCancelAmount = 232;

        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.Recall());
        Assert.Equal(409, error.StatusCode);
        Assert.Equal("AlreadyPaid", error.Code);
        Assert.Equal(PaymentStatuses.Paid, (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(PaymentStatuses.Paid, (await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task RecallInPreparedStateReturnsPendingReconciliationWhenPayOsUnavailable()
    {
        await using var fixture = await Fixture.Create(status: "Prepared");
        var qr = await fixture.CreateQr();
        fixture.Provider.Offline = true;

        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.Recall());
        Assert.Equal(409, error.StatusCode);
        Assert.Equal("PendingReconciliation", error.Code);

        var qrAfter = await fixture.PayOs.GetById(qr.PaymentId, default);
        Assert.False(qrAfter.IsVerifiedZero);
        Assert.Equal("Prepared", (await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).Status);
        Assert.Null((await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).PresentedAt);
    }

    [Fact]
    public async Task RecallWithoutAnyVietQrMovesToPreparedAndKeepsBillLines()
    {
        await using var fixture = await Fixture.Create();
        var recalled = await fixture.Recall();
        Assert.Equal("Prepared", recalled.CheckoutStatus);
        Assert.Null(recalled.PresentedAt);
        Assert.Equal(fixture.BillId, recalled.Bill.BillId);
        Assert.Single(recalled.Bill.Items);
    }

    [Fact]
    public async Task RecallRejectsWithAlreadyPaidWhenPayOsSettledBeforeOrDuringCancel()
    {
        await using var fixture = await Fixture.Create();
        await fixture.CreateQr();
        fixture.Provider.SettleAndRejectCancelAmount = 232;

        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.Recall());
        Assert.Equal(409, error.StatusCode);
        Assert.Equal("AlreadyPaid", error.Code);

        var bill = await fixture.Db.Bills.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentStatuses.Paid, bill.Status);
        var checkout = await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentStatuses.Paid, checkout.Status);
    }

    [Fact]
    public async Task RecallRejectsWithPendingReconciliationWhenPayOsIsUnavailableAndKeepsPresented()
    {
        await using var fixture = await Fixture.Create();
        await fixture.CreateQr();
        var originalPresentedAt = (await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).PresentedAt;

        fixture.Provider.Offline = true;
        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.Recall());
        Assert.Equal(409, error.StatusCode);
        Assert.Equal("PendingReconciliation", error.Code);

        var checkout = await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync();
        Assert.Equal("Presented", checkout.Status);
        Assert.Equal(originalPresentedAt, checkout.PresentedAt);
    }

    [Fact]
    public async Task RecallRejectsWithPendingReconciliationWhenPayOsRequiresReview()
    {
        await using var fixture = await Fixture.Create();
        var qr = await fixture.CreateQr();
        var payment = await fixture.Db.Payments.SingleAsync(value => value.PaymentId == qr.PaymentId);
        payment.Status = PayOsStates.ReviewRequired;
        await fixture.Db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.Recall());
        Assert.Equal(409, error.StatusCode);
        Assert.Equal("PendingReconciliation", error.Code);
        Assert.Equal("Presented", (await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task RecallRejectsWithPendingCashHandoverWhenWaiterHasUnconfirmedHandover()
    {
        await using var fixture = await Fixture.Create();
        await fixture.CreateQr();
        await fixture.ReportHandover(300m);

        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.Recall());
        Assert.Equal(409, error.StatusCode);
        Assert.Equal("PendingCashHandover", error.Code);
        Assert.Equal("Presented", (await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task RecallRejectsWithCollectionReservedWhenBillIsInActivePaymentCollection()
    {
        await using var fixture = await Fixture.Create();
        await fixture.CreateCollectionDraft();

        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.Recall());
        Assert.Equal(409, error.StatusCode);
        Assert.Equal("CollectionReserved", error.Code);
        Assert.Equal("Presented", (await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).Status);
    }

    [Theory]
    [InlineData("waiter", false)]
    [InlineData("manager", false)]
    [InlineData("admin", true)]
    public async Task RecallIsRestrictedToReceivingCashierOnActiveShift(string role, bool isAdmin)
    {
        await using var fixture = await Fixture.Create();
        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.RecallAs(role, isAdmin));
        Assert.Equal(403, error.StatusCode);
        Assert.Equal("Presented", (await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).Status);
    }

    [Theory]
    [InlineData("Prepared")]
    [InlineData("Presented")]
    public async Task CancelBillRetainsAuditReleasesSessionAndRetryDoesNotReleaseAgain(string status)
    {
        await using var fixture = await Fixture.Create(status);
        var original = await fixture.Db.BillLines.AsNoTracking().Select(value => value.BillLineId).ToArrayAsync();
        var result = await fixture.CancelBill();
        Assert.Equal("Released", result.Status);
        Assert.True(result.OrderingReopened);
        Assert.Equal(fixture.BillId, result.BillId);
        Assert.Equal("Cancelled", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(original, await fixture.Db.BillLines.AsNoTracking().Select(value => value.BillLineId).ToArrayAsync());
        Assert.NotNull((await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).ReleasedAt);
        var replay = await fixture.CancelBill();
        Assert.Equal(result.BillId, replay.BillId);
        Assert.Equal(1, fixture.ReleaseCalls);
    }

    [Fact]
    public async Task CancelBillAutomaticallyClosesQrOnlyAfterVerifiedZero()
    {
        await using var fixture = await Fixture.Create();
        var qr = await fixture.CreateQr();
        Assert.True((await fixture.CancelBill()).OrderingReopened);
        Assert.True((await fixture.PayOs.GetById(qr.PaymentId, default)).IsVerifiedZero);
        Assert.Equal(1, fixture.Provider.CancelCalls);
        Assert.Equal("Cancelled", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task CancelBillDetectsPayOsSettlementDuringCancellationAndKeepsPaidBill()
    {
        await using var fixture = await Fixture.Create();
        await fixture.CreateQr();
        fixture.Provider.SettleAndRejectCancelAmount = 232;
        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.CancelBill());
        Assert.Equal("AlreadyPaid", error.Code);
        Assert.Equal("Paid", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(0, fixture.ReleaseCalls);
    }

    [Fact]
    public async Task CancelBillDoesNotInferZeroWhenProviderIsUnavailable()
    {
        await using var fixture = await Fixture.Create();
        await fixture.CreateQr();
        fixture.Provider.Offline = true;
        Assert.Equal("PendingReconciliation", (await Assert.ThrowsAsync<BillingException>(() => fixture.CancelBill())).Code);
        Assert.Equal("Unpaid", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        Assert.Null((await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).ReleasedAt);
        Assert.Equal(0, fixture.ReleaseCalls);
    }

    [Fact]
    public async Task CancelBillRecoversAfterPointReleaseFailsWithoutFreeingBillingReservation()
    {
        await using var fixture = await Fixture.Create();
        fixture.FailPointRelease(true);
        Assert.Equal("CancellationPending", (await Assert.ThrowsAsync<BillingException>(() => fixture.CancelBill())).Code);
        Assert.Equal("Cancelled", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        var pending = await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync();
        Assert.Equal("ReleasePending", pending.Status);
        Assert.Null(pending.ReleasedAt);
        Assert.Equal(0, fixture.ReleaseCalls);
        fixture.FailPointRelease(false);
        Assert.True((await fixture.CancelBill()).OrderingReopened);
        Assert.Equal(1, fixture.ReleaseCalls);
    }

    [Fact]
    public async Task CancelBillRejectsPendingCashAndCollectionReservations()
    {
        await using var fixture = await Fixture.Create();
        await fixture.CreateQr();
        await fixture.ReportHandover(300m);
        Assert.Equal("PendingCashHandover", (await Assert.ThrowsAsync<BillingException>(() => fixture.CancelBill())).Code);
        await using var second = await Fixture.Create();
        await second.CreateCollectionDraft();
        Assert.Equal("CollectionReserved", (await Assert.ThrowsAsync<BillingException>(() => second.CancelBill())).Code);
    }

    [Theory]
    [InlineData("waiter", false)]
    [InlineData("manager", false)]
    [InlineData("admin", true)]
    public async Task CancelBillRequiresReceivingCashierWithActiveShift(string role, bool isAdmin)
    {
        await using var fixture = await Fixture.Create();
        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.CancelBillAs(role, isAdmin));
        Assert.Equal(403, error.StatusCode);
        Assert.Equal("Unpaid", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(0, fixture.ReleaseCalls);
    }

    [Fact]
    public async Task CancelBillRetriesOrderingFailureWithoutDroppingBillingReservation()
    {
        await using var fixture = await Fixture.Create();
        fixture.FailOrderingRelease(true);
        Assert.Equal("CancellationPending", (await Assert.ThrowsAsync<BillingException>(() => fixture.CancelBill())).Code);
        Assert.Null((await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).ReleasedAt);
        Assert.Equal("ReleasePending", (await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync()).Status);
        fixture.FailOrderingRelease(false);
        Assert.True((await fixture.CancelBill()).OrderingReopened);
        Assert.Equal("Cancelled", (await fixture.Db.Bills.AsNoTracking().SingleAsync()).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelBillRechecksFreshProviderEvidenceBeforeReleasingBillingReservation(bool paid)
    {
        await using var fixture = await Fixture.Create();
        await fixture.CreateQr();
        fixture.ChangeEvidenceDuringRelease(paid);
        var error = await Assert.ThrowsAsync<BillingException>(() => fixture.CancelBill());
        Assert.Equal(paid ? "AlreadyPaid" : "PendingReconciliation", error.Code);
        var checkout = await fixture.Db.BillCheckouts.AsNoTracking().SingleAsync();
        Assert.Equal("ReleasePending", checkout.Status);
        Assert.Null(checkout.ReleasedAt);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly CashPaymentServiceTests.Fixture _core;
        private readonly BillingAccessScope _cashierScope;
        private readonly BillingAccessScope _waiterScope;
        public BillingDbContext Db => _core.Db;
        public Guid BillId => _core.Bill.BillId;
        public FakeProvider Provider { get; } = new();
        public PayOsPaymentService PayOs { get; }
        public PaymentService Payments { get; }
        public CashHandoverService Handovers { get; }
        public BillCheckoutService Checkouts { get; }
        public PaymentCollectionService Collections { get; }

        private Fixture(CashPaymentServiceTests.Fixture core)
        {
            _core = core;
            _cashierScope = core.Core.Actor.Scope;
            _waiterScope = new BillingAccessScope
            {
                UserId = Guid.NewGuid(),
                RoleId = "waiter",
                RestaurantIds = [core.Bill.RestaurantId]
            };

            var db = core.Db;
            var paymentsRepo = new PaymentRepository(db);
            var billsRepo = new BillRepository(db);
            var checkoutsRepo = new BillCheckoutRepository(db);
            var shiftsRepo = new CashShiftRepository(db);
            var registersRepo = new CashRegisterRepository(db);
            var methodsRepo = new PaymentMethodRepository(db);
            var webhooksRepo = new PaymentWebhookRepository(db);
            var handoversRepo = new CashHandoverRepository(db);
            var movementsRepo = new CashMovementRepository(db);
            var collectionsRepo = new PaymentCollectionRepository(db);
            var uow = new UnitOfWork<BillingDbContext>(db);
            var accessRoles = Options.Create(new CashRegisterAccessSettings
            {
                CashierRoleIds = ["cashier"],
                ManagerRoleIds = ["manager"],
                WaiterRoleIds = ["waiter"]
            });
            var cashSettings = Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            });
            var payOsSettings = Options.Create(new PayOsSettings
            {
                Enabled = true
            });

            PayOs = new PayOsPaymentService(paymentsRepo, billsRepo, checkoutsRepo, shiftsRepo, registersRepo,
                methodsRepo, webhooksRepo, uow, core.Core.Actor, core.Core.Service, core.Remote, Provider,
                accessRoles, payOsSettings, TimeProvider.System, new TestPaymentReviewClient(),
                new TestPaidSessionClosureClient(), collections: collectionsRepo);
            Payments = new PaymentService(paymentsRepo, billsRepo, checkoutsRepo, shiftsRepo, registersRepo,
                movementsRepo, uow, core.Core.Actor, core.Core.Service, core.Remote, accessRoles, cashSettings,
                TimeProvider.System, payOs: PayOs, methods: methodsRepo, closure: new TestPaidSessionClosureClient(),
                collections: collectionsRepo);
            Handovers = new CashHandoverService(handoversRepo, paymentsRepo, billsRepo, checkoutsRepo, registersRepo,
                shiftsRepo, methodsRepo, uow, core.Core.Actor, new PresentedReview(core.Bill.RestaurantId), Payments,
                accessRoles, cashSettings, TimeProvider.System, new TestPaidSessionClosureClient(), collectionsRepo);
            Checkouts = new BillCheckoutService(checkoutsRepo, billsRepo, uow, core.Remote, core.Core.Source,
                core.Core.Service, core.Core.Actor, accessRoles, TimeProvider.System, registersRepo, shiftsRepo,
                new PresentedReview(core.Bill.RestaurantId), new TestPaidSessionClosureClient(),
                payOs: PayOs, payments: paymentsRepo, collections: collectionsRepo, customers: core.Core.Customers);
            Collections = new PaymentCollectionService(collectionsRepo, billsRepo, paymentsRepo, shiftsRepo, uow,
                core.Core.Actor, core.Core.Service, TimeProvider.System, cashSettings);
        }

        public static async Task<Fixture> Create(string status = "Presented")
        {
            var core = await CashPaymentServiceTests.Fixture.Create();
            var shift = await core.Db.CashShifts.SingleAsync();
            var checkout = await core.Db.BillCheckouts.SingleAsync();
            var now = DateTime.UtcNow;
            checkout.Status = status;
            checkout.CashRegisterId = shift.CashRegisterId;
            checkout.SubmittedAt = now;
            checkout.PreparedByRef = shift.CashierUserRef;
            checkout.PreparedAt = now;
            checkout.PresentedAt = status == "Presented" ? now : null;
            core.Db.PaymentMethods.Add(new PaymentMethod
            {
                MethodCode = "BankTransfer",
                IsEnabled = true
            });
            await core.Db.SaveChangesAsync();
            return new Fixture(core);
        }

        public async Task<PayOsPaymentDTO> CreateQr()
        {
            _core.Core.Actor.Scope = _cashierScope;
            var (payment, _) = await PayOs.Create(_core.Bill.BillId, Guid.NewGuid().ToString(), new CreatePayOsPaymentDTO
            {
                CheckoutId = _core.CheckoutId,
                CashShiftId = _core.ShiftId
            }, default);
            return payment;
        }

        public int ReleaseCalls => _core.Remote.ReleaseCalls;

        public Task<BillCheckoutDTO> CancelBill()
        {
            _core.Core.Actor.Scope = _cashierScope;
            return Checkouts.CancelBill(_core.Core.Source.Value.TableSessionId, _core.CheckoutId, default);
        }

        public Task<BillCheckoutDTO> CancelBillAs(string role, bool isAdmin)
        {
            _core.Core.Actor.Scope = new BillingAccessScope
            {
                UserId = Guid.NewGuid(),
                RoleId = role,
                IsAdministrator = isAdmin,
                RestaurantIds = [_core.Bill.RestaurantId]
            };
            return Checkouts.CancelBill(_core.Core.Source.Value.TableSessionId, _core.CheckoutId, default);
        }

        public void FailOrderingRelease(bool enabled)
        {
            _core.Remote.ReleaseFailure = enabled ? new BillingException(503, "Ordering unavailable.") : null;
        }

        public void ChangeEvidenceDuringRelease(bool paid)
        {
            _core.Core.Customers.OnCancel = () =>
            {
                if (paid)
                {
                    Db.Database.ExecuteSqlInterpolated($"UPDATE Bill SET Status='Paid', PaidAt={DateTime.UtcNow} WHERE BillId={BillId}");
                }
                else
                {
                    Db.Database.ExecuteSqlInterpolated($"UPDATE Payment SET Status='ReviewRequired' WHERE BillId={BillId}");
                }
            };
        }

        public void FailPointRelease(bool enabled)
        {
            _core.Core.Customers.OnCancel = enabled
                ? () => throw new BillingException(503, "Customer unavailable.") : null;
        }

        public Task<PreparedBillDTO> Recall()
        {
            _core.Core.Actor.Scope = _cashierScope;
            return Checkouts.Recall(_core.Core.Source.Value.TableSessionId, _core.CheckoutId, default);
        }

        public Task<PreparedBillDTO> RecallAs(string role, bool isAdmin)
        {
            _core.Core.Actor.Scope = new BillingAccessScope
            {
                UserId = Guid.NewGuid(),
                RoleId = role,
                IsAdministrator = isAdmin,
                RestaurantIds = [_core.Bill.RestaurantId]
            };
            return Checkouts.Recall(_core.Core.Source.Value.TableSessionId, _core.CheckoutId, default);
        }

        public Task<PreparedBillDTO> PresentAtCounter()
        {
            _core.Core.Actor.Scope = _cashierScope;
            return Checkouts.PresentAtCounter(_core.Core.Source.Value.TableSessionId, _core.CheckoutId, default);
        }

        public Task<(PaymentDTO Payment, bool Created)> PayCash(decimal received)
        {
            _core.Core.Actor.Scope = _cashierScope;
            return Payments.PayCash(_core.Bill.BillId, Guid.NewGuid().ToString(), new CreateCashPaymentDTO
            {
                CheckoutId = _core.CheckoutId,
                CashShiftId = _core.ShiftId,
                CashReceived = received
            }, default);
        }

        public Task<(CashHandoverDTO Handover, bool Created)> ReportHandover(decimal received)
        {
            _core.Core.Actor.Scope = _waiterScope;
            return Handovers.Create(_core.Bill.BillId, Guid.NewGuid().ToString(), new CreateCashHandoverDTO
            {
                CheckoutId = _core.CheckoutId,
                CashReceived = received
            }, default);
        }

        public Task<PaymentCollectionResult> CreateCollectionDraft()
        {
            _core.Core.Actor.Scope = _cashierScope;
            return Collections.Create(_core.Bill.RestaurantId, Guid.NewGuid().ToString(), new PaymentCollectionRequest
            {
                CashShiftId = _core.ShiftId,
                BillIds = [_core.Bill.BillId]
            }, default);
        }

        public ValueTask DisposeAsync()
        {
            return _core.DisposeAsync();
        }
    }

    private sealed class PresentedReview(Guid restaurantId) : IPaymentReviewClient
    {
        public Task<Guid> GetResultRestaurantAsync(Guid sessionId, Guid requestId, CancellationToken ct)
        {
            return Task.FromResult(restaurantId);
        }

        public Task<(Guid RestaurantId, int PendingOrderCount)> GetReviewAsync(Guid sessionId, Guid requestId, CancellationToken ct)
        {
            return Task.FromResult((restaurantId, 0));
        }
    }

    private sealed class FakeProvider : IPayOsClient
    {
        private readonly Dictionary<long, PayOsProviderResult> _orders = new();
        private int _linkSequence;

        public bool IsConfigured => true;
        public bool Offline { get; set; }
        public long? SettleAndRejectCancelAmount { get; set; }
        public int CancelCalls { get; private set; }

        public void EnsureConfigured()
        {
        }

        public void EnsureCanCreate()
        {
        }

        public Task<PayOsProviderResult> CreateAsync(PayOsCreateCommand request, CancellationToken ct)
        {
            if (Offline)
            {
                throw new PayOsClientException("OutcomeUnknown");
            }

            if (!_orders.TryGetValue(request.OrderCode, out var existing))
            {
                _linkSequence++;
                existing = new PayOsProviderResult(request.OrderCode, request.Amount, "PENDING", $"link-{_linkSequence:D3}",
                    0, request.Amount, [], $"https://pay.example/link-{_linkSequence:D3}", $"qr-{_linkSequence:D3}");
                _orders[request.OrderCode] = existing;
            }

            return Task.FromResult(existing);
        }

        public Task<PayOsProviderResult> GetAsync(long orderCode, CancellationToken ct)
        {
            if (Offline || !_orders.TryGetValue(orderCode, out var existing))
            {
                throw new PayOsClientException("OutcomeUnknown");
            }

            return Task.FromResult(existing);
        }

        public Task<PayOsProviderResult> CancelAsync(long orderCode, string reason, CancellationToken ct)
        {
            CancelCalls++;
            if (Offline || !_orders.TryGetValue(orderCode, out var existing))
            {
                throw new PayOsClientException("OutcomeUnknown");
            }

            if (SettleAndRejectCancelAmount is long paidAmount)
            {
                _orders[orderCode] = existing with
                {
                    AmountPaid = paidAmount,
                    AmountRemaining = existing.Amount - paidAmount,
                    Status = "PAID",
                    Transactions = [new PayOsTransactionDTO($"BANK-{orderCode}", paidAmount)]
                };
                throw new PayOsClientException("AlreadyPaid");
            }

            var cancelled = existing with
            {
                Status = "CANCELLED"
            };
            _orders[orderCode] = cancelled;
            return Task.FromResult(cancelled);
        }

        public PayOsWebhookDTO VerifyWebhook(string payload)
        {
            throw new BillingException(400, "Invalid test signature.");
        }
    }
}

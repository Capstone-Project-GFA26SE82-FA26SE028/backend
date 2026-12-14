using Billing.BLL.Implements;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Implements;
using Billing.DAL.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Persistence.UnitOfWorks;

namespace Billing.Tests;

public sealed partial class CashPaymentSqlServerTests
{
    [BillingSqlServerFact]
    public async Task CollectionCashRequestsSerializeAndPostExactlyOneReceiptOnSqlServer()
    {
        var source = new BillServiceTests.BillSource();
        var actor = CashActor(source);
        var prepared = await PrepareCollection(source, actor);
        var key = Guid.NewGuid().ToString();
        async Task<int> Pay()
        {
            await using var db = Context();
            try
            {
                await CollectionPayments(db, source, actor, new PayOsPaymentServiceTests.FakeProvider()).PayCash(
                    source.Value.RestaurantId, prepared.Id, key, new CollectionPaymentRequest
                    {
                        CashShiftId = prepared.ShiftId,
                        CashReceived = 300
                    }, default);
                return 200;
            }
            catch (BillingException error)
            {
                return error.StatusCode;
            }
        }

        Assert.All(await Task.WhenAll(Pay(), Pay()), status => Assert.Equal(200, status));
        await using var verify = Context();
        Assert.Single(await verify.Payments.ToListAsync());
        Assert.Single(await verify.CashMovements.ToListAsync());
        Assert.Equal(1, await verify.Set<PaymentCollectionAttempt>().CountAsync(value => value.Status == "Paid"));
        var settlement = new PaymentSettlementService(new BillRepository(verify), new BillCheckoutRepository(verify),
            new PaymentRepository(verify), new UnitOfWork<BillingDbContext>(verify),
            Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }));
        Assert.Equal(prepared.CheckoutId, await settlement.GetVerifiedCheckout(source.Value.RestaurantId,
            source.Value.TableSessionId, default));
        Assert.Null((await verify.BillCheckouts.SingleAsync()).ReleasedAt);
    }

    [BillingSqlServerFact]
    public async Task CollectionWebhookAndCashRaceNeverPostTwoPaymentsOnSqlServer()
    {
        var source = new BillServiceTests.BillSource();
        var actor = CashActor(source);
        var prepared = await PrepareCollection(source, actor);
        var provider = new PayOsPaymentServiceTests.FakeProvider();
        await using (var initial = Context())
        {
            await CollectionPayments(initial, source, actor, provider).CreatePayOs(source.Value.RestaurantId,
                prepared.Id, Guid.NewGuid().ToString(), new CollectionPaymentRequest
                {
                    CashShiftId = prepared.ShiftId
                }, default);
        }

        provider.Settle(232);
        provider.Webhook = new PayOsWebhookDTO(provider.Value!.OrderCode, 232, "BANK-001",
            provider.Value.LinkId, "VND", "00", "hash", "event");
        async Task<int> Cash()
        {
            await using var db = Context();
            try
            {
                await CollectionPayments(db, source, actor, provider).PayCash(source.Value.RestaurantId,
                    prepared.Id, Guid.NewGuid().ToString(), new CollectionPaymentRequest
                    {
                        CashShiftId = prepared.ShiftId,
                        CashReceived = 300
                    }, default);
                return 200;
            }
            catch (BillingException error)
            {
                return error.StatusCode;
            }
        }

        async Task<bool> Webhook()
        {
            await using var db = Context();
            return await CollectionPayments(db, source, actor, provider).ProcessWebhook("signed-test-event", default);
        }

        var cashTask = Cash();
        await Task.WhenAll(Webhook(), Webhook(), cashTask);
        Assert.Equal(409, await cashTask);
        await using var verify = Context();
        Assert.Equal("BankTransfer", (await verify.Payments.SingleAsync()).MethodCode);
        Assert.Empty(await verify.CashMovements.ToListAsync());
        Assert.Equal("Paid", (await verify.Set<PaymentCollection>().SingleAsync()).Status);
    }

    [BillingSqlServerFact]
    public async Task CollectionCashWriteFailureRollsBackAndSameKeyCanRetryOnSqlServer()
    {
        var source = new BillServiceTests.BillSource();
        var actor = CashActor(source);
        var prepared = await PrepareCollection(source, actor);
        var key = Guid.NewGuid().ToString();
        await Execute(_connection, "CREATE TRIGGER TestRejectCollectionSale ON dbo.CashMovement AFTER INSERT AS THROW 51000, 'Injected cash write failure', 1;");
        await using (var failed = Context())
        {
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                CollectionPayments(failed, source, actor, new PayOsPaymentServiceTests.FakeProvider())
                    .PayCash(source.Value.RestaurantId, prepared.Id, key, new CollectionPaymentRequest
                    {
                        CashShiftId = prepared.ShiftId,
                        CashReceived = 300
                    }, default));
        }

        await using (var verify = Context())
        {
            Assert.Empty(await verify.Payments.ToListAsync());
            Assert.Empty(await verify.CashMovements.ToListAsync());
            Assert.Empty(await verify.Set<PaymentCollectionAttempt>().ToListAsync());
            Assert.Equal("Draft", (await verify.Set<PaymentCollection>().SingleAsync()).Status);
            Assert.Equal("Unpaid", (await verify.Bills.SingleAsync()).Status);
        }

        await Execute(_connection, "DROP TRIGGER TestRejectCollectionSale;");
        await using var retry = Context();
        var result = await CollectionPayments(retry, source, actor, new PayOsPaymentServiceTests.FakeProvider())
            .PayCash(source.Value.RestaurantId, prepared.Id, key, new CollectionPaymentRequest
            {
                CashShiftId = prepared.ShiftId,
                CashReceived = 300
            }, default);
        Assert.Equal("Paid", result.Status);
        Assert.Single(await retry.Payments.ToListAsync());
    }

    private async Task<(Guid Id, Guid ShiftId, Guid CheckoutId)> PrepareCollection(
        BillServiceTests.BillSource source, ShiftIdentity actor)
    {
        var prepared = await PrepareCash(source, actor);
        await using var db = Context();
        db.CashHandovers.Remove(await db.CashHandovers.SingleAsync());
        db.Payments.Remove(await db.Payments.SingleAsync());
        await db.SaveChangesAsync();
        var draft = new PaymentCollectionService(new PaymentCollectionRepository(db), new BillRepository(db),
            new PaymentRepository(db), new CashShiftRepository(db), new UnitOfWork<BillingDbContext>(db),
            actor, Service(db, source, actor), TimeProvider.System);
        var result = await draft.Create(source.Value.RestaurantId, Guid.NewGuid().ToString(), new PaymentCollectionRequest
        {
            CashShiftId = prepared.Body.CashShiftId,
            BillIds = [prepared.BillId]
        }, default);
        if (!await db.PaymentMethods.AnyAsync(value => value.MethodCode == "BankTransfer"))
        {
            db.PaymentMethods.Add(new PaymentMethod
            {
                MethodCode = "BankTransfer",
                IsEnabled = true
            });
            await db.SaveChangesAsync();
        }

        return (result.PaymentCollectionId, prepared.Body.CashShiftId, prepared.Body.CheckoutId);
    }

    private static PaymentCollectionPaymentService CollectionPayments(BillingDbContext db,
        BillServiceTests.BillSource source, ShiftIdentity actor, PayOsPaymentServiceTests.FakeProvider provider)
    {
        return new PaymentCollectionPaymentService(new PaymentCollectionRepository(db), new BillRepository(db),
            new PaymentRepository(db), new BillCheckoutRepository(db), new CashShiftRepository(db),
            new CashRegisterRepository(db), new PaymentMethodRepository(db), new CashMovementRepository(db),
            new UnitOfWork<BillingDbContext>(db), actor, Service(db, source, actor), provider,
            Options.Create(new CashPaymentSettings
            {
                MethodCode = "Cash"
            }), Options.Create(new PayOsSettings
            {
                Enabled = true,
                LinkLifetimeMinutes = 15
            }), TimeProvider.System);
    }
}

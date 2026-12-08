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

public sealed partial class CashPaymentSqlServerTests
{
    [BillingSqlServerFact]
    public async Task JointBillConcurrentSameKeyCreatesOneInvoiceAndTwoReservations()
    {
        var fixture = await PrepareJoint();
        await using var first = Context();
        await using var second = Context();
        var preview = await JointService(first, fixture).Preview(fixture.Restaurant, fixture.Request, default);
        fixture.Request.PreviewToken = preview.Preview.PreviewToken;
        var id = Guid.NewGuid();
        var replies = await Task.WhenAll(JointService(first, fixture).Create(fixture.Restaurant, id, fixture.Request, default),
            JointService(second, fixture).Create(fixture.Restaurant, id, fixture.Request, default));
        Assert.All(replies, reply => Assert.Equal(id, reply.BillId));
        await using var db = Context();
        Assert.Single(await db.Bills.ToListAsync());
        Assert.Equal(2, await db.BillCheckouts.CountAsync(value => value.ReleasedAt == null));
    }

    [BillingSqlServerFact]
    public async Task JointBillOverlappingRequestsCannotReserveTheSameSessionTwice()
    {
        var fixture = await PrepareJoint();
        await using var first = Context();
        await using var second = Context();
        var preview = await JointService(first, fixture).Preview(fixture.Restaurant, fixture.Request, default);
        fixture.Request.PreviewToken = preview.Preview.PreviewToken;
        async Task<int> Create(BillingDbContext db)
        {
            try
            {
                await JointService(db, fixture).Create(fixture.Restaurant, Guid.NewGuid(), fixture.Request, default);
                return 200;
            }
            catch (BillingException error)
            {
                return error.StatusCode;
            }
        }

        Assert.Equal(new[] { 200, 409 }, (await Task.WhenAll(Create(first), Create(second))).Order().ToArray());
        await using var check = Context();
        Assert.Single(await check.Bills.ToListAsync());
        Assert.Equal(2, await check.BillCheckouts.CountAsync(value => value.ReleasedAt == null));
    }

    [BillingSqlServerFact]
    public async Task JointBillCashAndCancellationCannotBothCompleteOnSqlServer()
    {
        var fixture = await PrepareJoint();
        Guid id;
        decimal amount;
        await using (var setup = Context())
        {
            var service = JointService(setup, fixture);
            var preview = await service.Preview(fixture.Restaurant, fixture.Request, default);
            fixture.Request.PreviewToken = preview.Preview.PreviewToken;
            id = Guid.NewGuid();
            var created = await service.Create(fixture.Restaurant, id, fixture.Request, default);
            amount = created.Preview.Bill.TotalAmount;
            await service.Print(fixture.Restaurant, id, default);
        }

        await using var paying = Context();
        await using var cancelling = Context();
        async Task<int> Pay()
        {
            try
            {
                var cash = new PaymentService(new PaymentRepository(paying), new BillRepository(paying),
                    new BillCheckoutRepository(paying), new CashShiftRepository(paying), new CashRegisterRepository(paying),
                    new CashMovementRepository(paying), new UnitOfWork<BillingDbContext>(paying), fixture.Actor,
                    JointBillReader(paying, fixture), new CashPaymentServiceTests.CheckoutSource(),
                    Options.Create(new CashRegisterAccessSettings
                    {
                        CashierRoleIds = ["cashier"]
                    }),
                    Options.Create(new CashPaymentSettings
                    {
                        MethodCode = "Cash"
                    }), TimeProvider.System,
                    methods: new PaymentMethodRepository(paying));
                await cash.PayCash(id, Guid.NewGuid().ToString(), new CreateCashPaymentDTO
                {
                    CheckoutId = id,
                    CashShiftId = fixture.Request.CashShiftId,
                    CashReceived = amount
                }, default);
                return 201;
            }
            catch (BillingException error)
            {
                return error.StatusCode;
            }
        }

        async Task<int> Cancel()
        {
            try
            {
                await JointService(cancelling, fixture).Cancel(fixture.Restaurant, id, default);
                return 200;
            }
            catch (BillingException error)
            {
                return error.StatusCode;
            }
        }

        var outcomes = await Task.WhenAll(Pay(), Cancel());
        Assert.Contains(409, outcomes);
        Assert.True(outcomes.Contains(201) || outcomes.Contains(200));
        await using var check = Context();
        var bill = await check.Bills.SingleAsync();
        if (bill.Status == "Paid")
        {
            Assert.Single(await check.Payments.ToListAsync());
            Assert.Single(await check.CashMovements.ToListAsync());
            Assert.Equal(2, await check.BillCheckouts.CountAsync(value => value.Status == "Paid"));
        }
        else
        {
            Assert.Equal("Cancelled", bill.Status);
            Assert.Empty(await check.Payments.ToListAsync());
            Assert.Empty(await check.CashMovements.ToListAsync());
            Assert.Equal(2, await check.BillCheckouts.CountAsync(value => value.ReleasedAt != null));
        }
    }

    private async Task<JointSqlFixture> PrepareJoint()
    {
        var template = new BillServiceTests.BillSource();
        var fixture = new JointSqlFixture
        {
            Actor = CashActor(template),
            Restaurant = template.Value.RestaurantId
        };
        fixture.Sources.Add(template.Value.TableSessionId, template.Value);
        var second = JsonSerializer.Deserialize<BillSourceDTO>(JsonSerializer.Serialize(template.Value))!;
        second.TableSessionId = Guid.NewGuid();
        second.Items[0].OrderItemId = Guid.NewGuid();
        second.Items[0].OriginalTableId = Guid.NewGuid();
        second.Items[0].Item.OrderId = Guid.NewGuid();
        fixture.Sources.Add(second.TableSessionId, second);
        await using var db = Context();
        var register = new CashRegister
        {
            CashRegisterId = Guid.NewGuid(),
            RestaurantId = fixture.Restaurant,
            Code = "JOINT"
        };
        var shift = new CashShift
        {
            CashShiftId = Guid.NewGuid(),
            CashRegisterId = register.CashRegisterId,
            CashierUserRef = fixture.Actor.Scope.UserId,
            Status = "Active",
            OpenedAt = DateTime.UtcNow
        };
        db.CashRegisters.Add(register);
        db.CashShifts.Add(shift);
        db.PaymentMethods.Add(new PaymentMethod
        {
            MethodCode = "Cash",
            IsEnabled = true
        });
        await db.SaveChangesAsync();
        fixture.Request.PrimarySessionId = template.Value.TableSessionId;
        fixture.Request.TableSessionIds = fixture.Sources.Keys.ToList();
        fixture.Request.CashShiftId = shift.CashShiftId;
        return fixture;
    }

    private static BillService JointBillReader(BillingDbContext db, JointSqlFixture f)
    {
        return new BillService(new BillRepository(db), new TaxFeePolicyRepository(db),
            new UnitOfWork<BillingDbContext>(db), f.Actor, f,
            Options.Create(new CashRegisterAccessSettings
            {
                CashierRoleIds = ["cashier"]
            }),
            Options.Create(new BillSettings
            {
                Currency = "VND",
                OrderPriceBasis = "Exclusive"
            }), TimeProvider.System);
    }

    private static JointBillService JointService(BillingDbContext db, JointSqlFixture f)
    {
        var bills = new BillRepository(db);
        var checks = new BillCheckoutRepository(db);
        var shifts = new CashShiftRepository(db);
        var work = new UnitOfWork<BillingDbContext>(db);
        var roles = Options.Create(new CashRegisterAccessSettings
        {
            CashierRoleIds = ["cashier"]
        });
        var payments = new PaymentRepository(db);
        var payOs = new PayOsPaymentService(payments, bills, checks, shifts, new CashRegisterRepository(db),
            new PaymentMethodRepository(db), new PaymentWebhookRepository(db), work, f.Actor, JointBillReader(db, f),
            new CashPaymentServiceTests.CheckoutSource(), new PayOsPaymentServiceTests.FakeProvider(), roles,
            Options.Create(new PayOsSettings()), TimeProvider.System, new TestPaymentReviewClient(), new TestPaidSessionClosureClient());
        return new JointBillService(new JointBillRepository(db), bills, checks, payments, shifts,
            new TaxFeePolicyRepository(db), new VoucherRepository(db), work, f.Actor, f, f,
            new BillServiceTests.BillCustomerClient(), new JointBillTests.Remote(), payOs, roles,
            Options.Create(new BillSettings
            {
                Currency = "VND",
                OrderPriceBasis = "Exclusive"
            }), TimeProvider.System);
    }

    private sealed class JointSqlFixture : IBillSourceClient, IBillingSessionDisplayClient
    {
        public Guid Restaurant { get; init; }
        public ShiftIdentity Actor { get; init; } = null!;
        public JointBillRequest Request { get; } = new();
        public Dictionary<Guid, BillSourceDTO> Sources { get; } = [];

        public Task<BillSourceDTO> GetBySessionAsync(Guid sessionId, CancellationToken ct)
        {
            return Task.FromResult(Sources[sessionId]);
        }

        public Task<IReadOnlyDictionary<Guid, BillingSessionDisplayDTO>> GetByIdsAsync(Guid restaurantId,
            IReadOnlyList<Guid> sessionIds, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<Guid, BillingSessionDisplayDTO>>(sessionIds.ToDictionary(id => id,
                id => new BillingSessionDisplayDTO(id, Restaurant, 2, DateTimeOffset.UtcNow,
                    [new BillingTableDisplayDTO(Sources[id].Items[0].OriginalTableId, id.ToString(), Guid.Empty, "Hall")])));
        }
    }
}

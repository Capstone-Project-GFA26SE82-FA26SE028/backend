using Customer.BLL.Implements;
using Customer.Common.DTOs;
using Customer.Common.Exceptions;
using Customer.DAL.Implements;
using Customer.DAL.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.RestaurantIsolation;
using Shared.Persistence.UnitOfWorks;
using Xunit;

namespace Customer.Tests;

public sealed class LoyaltySqlServerTests : IAsyncLifetime
{
    private readonly string database = "TestLoyalty_" + Guid.NewGuid().ToString("N");
    private readonly Guid restaurant = Guid.NewGuid();
    private string master = string.Empty;
    private string connection = string.Empty;
    private bool created;

    public async Task InitializeAsync()
    {
        var configured = Environment.GetEnvironmentVariable("UNICODE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured))
        {
            return;
        }

        var settings = new SqlConnectionStringBuilder(configured)
        {
            InitialCatalog = "master",
            Pooling = false
        };
        master = settings.ConnectionString;
        await Sql(master, $"CREATE DATABASE [{database}];");
        created = true;
        settings.InitialCatalog = database;
        connection = settings.ConnectionString;
        await using var db = Context();
        await db.Database.EnsureCreatedAsync();
        db.LoyaltyTiers.Add(new LoyaltyTier
        {
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = "BRONZE",
            LoyaltyTierName = "Đồng",
            RestaurantId = restaurant
        });
        db.LoyaltyPolicies.Add(new LoyaltyPolicy
        {
            PolicyId = Guid.NewGuid(),
            Version = 1,
            SpendPerPoint = 1000,
            MoneyPerRedeemedPoint = 100,
            EffectiveFrom = DateTime.UtcNow.AddDays(-1),
            RestaurantId = restaurant
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (created)
        {
            if (!database.StartsWith("TestLoyalty_", StringComparison.Ordinal)
                || !Guid.TryParseExact(database[12..], "N", out _))
            {
                throw new InvalidOperationException("Refuse to drop an unowned database.");
            }

            await Sql(master, $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
        }
    }

    [LoyaltySqlFact]
    public async Task ConcurrentPhoneAliasesCreateOneProfileAtTheSameRestaurant()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async index =>
        {
            await using var db = Context();
            return await Service(db).GetOrCreate(new CreateCustomerDTO
            {
                PhoneNumber = index % 2 == 0 ? "912345678" : "+84912345678"
            }, default);
        }));
        Assert.Single(results.Select(value => value.CustomerId).Distinct());
        await using var read = Context();
        Assert.Equal(1, await read.Customers.CountAsync());
        Assert.Empty(await read.LoyaltyEntries.ToListAsync());
    }

    [LoyaltySqlFact]
    public async Task ConcurrentEarnAndCommitRecordOneLedgerEntryForEachOperation()
    {
        Guid customer;
        await using (var db = Context())
        {
            customer = (await Service(db).GetOrCreate(new CreateCustomerDTO
            {
                PhoneNumber = "0912345678"
            }, default)).CustomerId;
        }

        var bill = Guid.NewGuid();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var db = Context();
            await Service(db).EarnPoints(new LoyaltyEarnRequestDTO
            {
                CustomerId = customer,
                BillId = bill,
                FinalAmount = 100000
            }, default);
        }));
        await using (var db = Context())
        {
            Assert.Equal(1, await db.LoyaltyEntries.CountAsync());
            Assert.Equal(100, (await Service(db).GetByPhone("912345678", default))!.AvailablePoints);
            await Service(db).ReservePoints(new PointReservationRequestDTO
            {
                CustomerId = customer,
                BillId = bill,
                Points = 10
            }, default);
        }

        await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var db = Context();
            await Service(db).CommitPoints(bill, default);
        }));
        await using var verify = Context();
        Assert.Equal(2, await verify.LoyaltyEntries.CountAsync());
        Assert.Equal(90, (await Service(verify).GetByPhone("0912345678", default))!.AvailablePoints);
    }

    [LoyaltySqlFact]
    public async Task DifferentBillsCannotReserveTheSameAvailablePointsTwice()
    {
        Guid customer;
        await using (var db = Context())
        {
            customer = (await Service(db).GetOrCreate(new CreateCustomerDTO
            {
                PhoneNumber = "0912345678"
            }, default)).CustomerId;
            await Service(db).EarnPoints(new LoyaltyEarnRequestDTO
            {
                CustomerId = customer,
                BillId = Guid.NewGuid(),
                FinalAmount = 100000
            }, default);
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var db = Context();
            try
            {
                await Service(db).ReservePoints(new PointReservationRequestDTO
                {
                    CustomerId = customer,
                    BillId = Guid.NewGuid(),
                    Points = 80
                }, default);
                return true;
            }
            catch (CustomerException error) when (error.StatusCode == 400)
            {
                return false;
            }
        }));
        Assert.Single(results, value => value);
        await using var verify = Context();
        Assert.Equal(1, await verify.PointReservations.CountAsync(value => value.Status == "Pending"));
    }

    private CustomerDbContext Context()
    {
        var scope = new RestaurantDataScope();
        scope.Select(restaurant);
        return new CustomerDbContext(new DbContextOptionsBuilder<CustomerDbContext>().UseSqlServer(connection).Options, scope);
    }

    private static CustomerLoyaltyService Service(CustomerDbContext db)
    {
        return new CustomerLoyaltyService(new CustomerRepository(db), new LoyaltyRepository(db),
            new CustomerTransaction(new UnitOfWork<CustomerDbContext>(db)), TimeProvider.System,
            new CustomerTestFixture.TestLoyaltyManagerAccess());
    }

    private static async Task Sql(string value, string sql)
    {
        await using var db = new SqlConnection(value);
        await db.OpenAsync();
        await using var command = new SqlCommand(sql, db);
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class LoyaltySqlFactAttribute : FactAttribute
{
    public LoyaltySqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("UNICODE_TEST_CONNECTION")))
        {
            Skip = "Requires disposable SQL Server test connection.";
        }
    }
}

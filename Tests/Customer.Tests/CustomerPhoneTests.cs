using Customer.Common.DTOs;
using Customer.Common.Exceptions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Customer.Tests;

public sealed class CustomerPhoneTests
{
    [Fact]
    public async Task BelowThresholdSpendIsRecordedOnceWithoutInventingPoints()
    {
        using var fixture = new CustomerTestFixture();
        var customer = await fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = "0912345678"
        }, default);
        var request = new LoyaltyEarnRequestDTO
        {
            CustomerId = customer.CustomerId,
            BillId = Guid.NewGuid(),
            FinalAmount = 50000
        };
        Assert.Equal(0, (await fixture.LoyaltyService.EarnPoints(request, default)).PointsEarned);
        Assert.Equal(0, (await fixture.LoyaltyService.EarnPoints(request, default)).PointsEarned);
        var entry = Assert.Single(await fixture.Db.LoyaltyEntries.ToListAsync());
        Assert.Equal(0, entry.SignedPoint);
        Assert.Equal(50000, entry.EligibleSpend);
        Assert.Equal(50000, (await fixture.LoyaltyService.GetByPhone("912345678", default))!.TotalSpent);
    }

    [Theory]
    [InlineData("912345678")]
    [InlineData("0912345678")]
    [InlineData("+84 912 345 678")]
    [InlineData("84-912-345-678")]
    [InlineData("(0912) 345.678")]
    public async Task AcceptedFormatsUseOneCanonicalProfileWithoutAwardingPoints(string input)
    {
        using var fixture = new CustomerTestFixture();
        var original = await fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = "0912345678"
        }, default);
        var result = await fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = input
        }, default);
        var lookup = await fixture.LoyaltyService.GetByPhone(input, default);
        Assert.Equal(original.CustomerId, result.CustomerId);
        Assert.Equal(original.CustomerId, lookup!.CustomerId);
        Assert.Equal("0912345678", result.NormalizedPhone);
        Assert.Single(await fixture.Db.Customers.ToListAsync());
        Assert.Empty(await fixture.Db.LoyaltyEntries.ToListAsync());
    }

    [Theory]
    [InlineData("09123")]
    [InlineData("091234567")]
    [InlineData("abc0912345678")]
    [InlineData("8491234567")]
    [InlineData("+840912345678")]
    [InlineData("+1 912 345 678")]
    [InlineData("0000000000")]
    [InlineData("٠٩١٢٣٤٥٦٧٨")]
    public async Task InvalidPhoneCannotCreateOrLookupAProfile(string input)
    {
        using var fixture = new CustomerTestFixture();
        var create = await Assert.ThrowsAsync<CustomerException>(() => fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = input
        }, default));
        Assert.Equal(400, create.StatusCode);
        var lookup = await Assert.ThrowsAsync<CustomerException>(() => fixture.LoyaltyService.GetByPhone(input, default));
        Assert.Equal(400, lookup.StatusCode);
        Assert.Empty(await fixture.Db.Customers.ToListAsync());
    }

    [Fact]
    public async Task LegacyNineDigitProfileIsReusedWithoutRewritingHistory()
    {
        using var fixture = new CustomerTestFixture();
        var original = await fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = "0912345678"
        }, default);
        var stored = await fixture.Db.Customers.SingleAsync();
        stored.NormalizedPhone = "912345678";
        await fixture.Db.SaveChangesAsync();
        var result = await fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = "+84912345678"
        }, default);
        Assert.Equal(original.CustomerId, result.CustomerId);
        Assert.Equal("0912345678", result.NormalizedPhone);
        Assert.Equal("912345678", (await fixture.Db.Customers.SingleAsync()).NormalizedPhone);
        Assert.Empty(await fixture.Db.LoyaltyEntries.ToListAsync());
    }

    [Fact]
    public async Task ConflictingLegacyProfilesRequireReconciliationWithoutMergingPoints()
    {
        using var fixture = new CustomerTestFixture();
        await fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = "0912345678"
        }, default);
        var first = await fixture.Db.Customers.SingleAsync();
        fixture.Db.Customers.Add(new Customer.DAL.Models.Customer
        {
            CustomerId = Guid.NewGuid(),
            NormalizedPhone = "912345678",
            CustomerName = "Legacy profile",
            LoyaltyTierId = first.LoyaltyTierId
        });
        await fixture.Db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<CustomerException>(() => fixture.LoyaltyService.GetByPhone("0912345678", default));
        Assert.Equal(409, error.StatusCode);
        Assert.Equal(2, await fixture.Db.Customers.CountAsync());
        Assert.Empty(await fixture.Db.LoyaltyEntries.ToListAsync());
    }

    [Fact]
    public async Task RetryCannotMoveAnEarnedBillToAnotherCustomerOrAmount()
    {
        using var fixture = new CustomerTestFixture();
        var first = await fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = "0912345678"
        }, default);
        var other = await fixture.LoyaltyService.GetOrCreate(new CreateCustomerDTO
        {
            PhoneNumber = "0987654321"
        }, default);
        var bill = Guid.NewGuid();
        await fixture.LoyaltyService.EarnPoints(new LoyaltyEarnRequestDTO
        {
            CustomerId = first.CustomerId,
            BillId = bill,
            FinalAmount = 100000
        }, default);
        foreach (var request in new[]
        {
            new LoyaltyEarnRequestDTO
            {
                CustomerId = other.CustomerId,
                BillId = bill,
                FinalAmount = 100000
            },
            new LoyaltyEarnRequestDTO
            {
                CustomerId = first.CustomerId,
                BillId = bill,
                FinalAmount = 200000
            }
        })
        {
            var error = await Assert.ThrowsAsync<CustomerException>(() => fixture.LoyaltyService.EarnPoints(request, default));
            Assert.Equal(409, error.StatusCode);
        }

        Assert.Single(await fixture.Db.LoyaltyEntries.ToListAsync());
    }
}

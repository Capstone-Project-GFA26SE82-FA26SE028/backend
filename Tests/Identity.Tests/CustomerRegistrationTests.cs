using Identity.Common.DTOs;
using Identity.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Identity.Tests;

public sealed partial class UserManagementTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ten dang nhap")]
    [InlineData("ab")]
    [InlineData("...-")]
    [InlineData("nhan@vien")]
    [InlineData("nhan\u200bvien")]
    public async Task RegistrationRequiresAValidUserName(string userName)
    {
        var auth = await PrepareAuth();
        var response = await auth.Register(new RegisterCustomerDTO
        {
            UserName = userName,
            Email = "missing-name@example.test",
            Password = "CustomerPassword123!",
            FullName = "Online customer"
        }, default);

        Assert.Equal(400, response.StatusCode);
        Assert.Contains("đăng nhập", response.Message);
        Assert.False(await db.Users.AnyAsync(user => user.Email == "missing-name@example.test"));
    }

    [Fact]
    public async Task CustomerRegistersWithoutStaffPrivilegesAndCanSignIn()
    {
        var auth = await PrepareAuth();
        if (!await db.Roles.AnyAsync(role => role.RoleId == "customer"))
        {
            db.Roles.Add(new Role
            {
                RoleId = "customer",
                RoleName = "Customer"
            });
            await db.SaveChangesAsync();
        }

        var body = new RegisterCustomerDTO
        {
            UserName = "  OnlineCustomer  ",
            Email = "online@example.test",
            Password = "CustomerPassword123!",
            FullName = "Online customer",
            PhoneNumber = "0901234567"
        };
        Assert.Equal(201, (await auth.Register(body, default)).StatusCode);
        var user = await db.Users.SingleAsync(value => value.Email == body.Email);
        Assert.Equal("OnlineCustomer", user.UserName);
        Assert.Equal("customer", user.RoleId);
        Assert.True(user.IsActive);
        Assert.NotEqual(body.Password, user.PasswordHash);
        Assert.Equal(409, (await auth.Register(body, default)).StatusCode);
        Assert.Equal(409, (await auth.Register(new RegisterCustomerDTO
        {
            UserName = "onlinecustomer",
            Email = "other@example.test",
            Password = body.Password,
            FullName = body.FullName
        }, default)).StatusCode);
        Assert.False(await db.Users.AnyAsync(value => value.Email == "other@example.test"));
        Assert.Equal(409, (await auth.Register(new RegisterCustomerDTO
        {
            UserName = "AnotherCustomer",
            Email = body.Email.ToUpperInvariant(),
            Password = body.Password,
            FullName = body.FullName
        }, default)).StatusCode);
        Assert.Equal(200, (await auth.Login(new AuthDTO.LoginDTO
        {
            Email = "onlinecustomer",
            Password = body.Password
        })).StatusCode);
    }
}

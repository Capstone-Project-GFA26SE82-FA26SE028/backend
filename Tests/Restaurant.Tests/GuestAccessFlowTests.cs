using System.Net;
using System.Net.Http.Json;
using ApiGateway.DTOs.Restaurant;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Restaurant.DAL.Models;
using Xunit;

namespace Restaurant.Tests;

public sealed partial class GatewayFlowTests
{
    [Fact]
    public async Task ConfiguredLifetimeAppliesToCookieAndStoredAccess()
    {
        var options = _restaurant.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Restaurant.Common.Settings.GuestAccessSettings>>();
        options.Value.LifetimeHours = 2;
        var session = await CreateGuestSession();
        var before = DateTime.UtcNow;
        var response = await _http.PostAsJsonAsync(
            $"/api/table-sessions/{session.TableSessionId}/guest-access/join", new { phoneOrCode = "123" });
        var result = await Read<ApiGateway.DTOs.Restaurant.GuestAccessDto>(response);
        Assert.InRange(result.ExpiresAt, before.AddHours(2).AddSeconds(-1), DateTime.UtcNow.AddHours(2).AddSeconds(1));
        var cookie = Microsoft.Net.Http.Headers.SetCookieHeaderValue.Parse(response.Headers.GetValues("Set-Cookie").Single());
        Assert.InRange(Math.Abs((cookie.Expires!.Value.UtcDateTime - result.ExpiresAt).TotalSeconds), 0, 1);
        using var scope = _restaurant.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
        Assert.Equal(result.ExpiresAt, (await db.GuestAccesses.SingleAsync()).ExpiredAt);
    }

    [Theory]
    [InlineData("0123456789")]
    [InlineData("789")]
    public async Task GuestCanJoinRetryWrongCodeAndReuseCookie(string firstInput)
    {
        var session = await CreateGuestSession();
        var url = $"/api/table-sessions/{session.TableSessionId}/guest-access";
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(url + "/me")).StatusCode);
        var started = DateTime.UtcNow;
        var response = await _http.PostAsJsonAsync(url + "/join", new { phoneOrCode = firstInput });
        var result = await Read<ApiGateway.DTOs.Restaurant.GuestAccessDto>(response);
        Assert.InRange(result.ExpiresAt, started.AddHours(12).AddSeconds(-1), DateTime.UtcNow.AddHours(12).AddSeconds(1));
        var cookie = response.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", cookie.ToLowerInvariant());
        Assert.Contains("samesite=lax", cookie.ToLowerInvariant());
        Assert.DoesNotContain("token", (await response.Content.ReadAsStringAsync()).ToLowerInvariant());

        using var scope = _restaurant.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
        var hash = (await db.TableSessions.SingleAsync()).JoinCodeHash;
        Assert.NotEqual(firstInput, hash);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(HttpStatusCode.Forbidden,
                (await _http.PostAsJsonAsync(url + "/join", new { phoneOrCode = "000" })).StatusCode);
        }

        Assert.Single(await db.GuestAccesses.ToListAsync());
        await Read<ApiGateway.DTOs.Restaurant.GuestAccessDto>(
            await _http.PostAsJsonAsync(url + "/join", new { phoneOrCode = "789" }));
        db.ChangeTracker.Clear();
        Assert.Equal(hash, (await db.TableSessions.SingleAsync()).JoinCodeHash);
        _http.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        await Read<ApiGateway.DTOs.Restaurant.GuestAccessDto>(await _http.GetAsync(url + "/me"));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _http.GetAsync($"/api/table-sessions/{Guid.NewGuid()}/guest-access/me")).StatusCode);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("closed")]
    public async Task InvalidGuestAccessCannotBeReused(string reason)
    {
        var session = await CreateGuestSession();
        var url = $"/api/table-sessions/{session.TableSessionId}/guest-access";
        var response = await _http.PostAsJsonAsync(url + "/join", new { phoneOrCode = "123" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _http.DefaultRequestHeaders.Add("Cookie", response.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        using var scope = _restaurant.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
        var guest = await db.GuestAccesses.Include(x => x.TableSession).SingleAsync();
        if (reason == "expired")
        {
            guest.ExpiredAt = DateTime.UtcNow.AddMinutes(-1);
        }
        else if (reason == "revoked")
        {
            guest.RevokedAt = DateTime.UtcNow;
        }
        else
        {
            guest.TableSession.ClosedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(url + "/me")).StatusCode);
        if (reason == "closed")
        {
            Assert.Equal(HttpStatusCode.Conflict,
                (await _http.PostAsJsonAsync(url + "/join", new { phoneOrCode = "123" })).StatusCode);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("abc")]
    [InlineData("1234567890")]
    public async Task InvalidJoinInputDoesNotSetCodeOrGrantAccess(string input)
    {
        var session = await CreateGuestSession();
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync(
            $"/api/table-sessions/{session.TableSessionId}/guest-access/join", new { phoneOrCode = input })).StatusCode);
        using var scope = _restaurant.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
        Assert.Null((await db.TableSessions.SingleAsync()).JoinCodeHash);
        Assert.Empty(await db.GuestAccesses.ToListAsync());
    }

    [Fact]
    public async Task GuestJoinWithCustomerIdSetsLoyaltyCustomerRefOnTableSession()
    {
        var session = await CreateGuestSession();
        using var scope = _restaurant.Services.CreateScope();
        var guestService = scope.ServiceProvider.GetRequiredService<Restaurant.BLL.Interfaces.IGuestAccessService>();
        var customerId = Guid.NewGuid();

        await guestService.Join(session.TableSessionId, "0987654321", customerId, default);

        var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
        var dbSession = await db.TableSessions.FindAsync(session.TableSessionId);
        Assert.Equal(customerId, dbSession!.LoyaltyCustomerRef);

        await guestService.Join(session.TableSessionId, "321", Guid.NewGuid(), default);
        db.ChangeTracker.Clear();
        var reloaded = await db.TableSessions.FindAsync(session.TableSessionId);
        Assert.Equal(customerId, reloaded!.LoyaltyCustomerRef);
    }

    [Fact]
    public async Task BillingSessionInfoReturnsLinkedLoyaltyCustomerRef()
    {
        var session = await CreateGuestSession();
        using var scope = _restaurant.Services.CreateScope();
        var httpContextAccessor = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        httpContext.Request.Headers.Authorization = "Bearer admin";
        httpContextAccessor.HttpContext = httpContext;

        var guestService = scope.ServiceProvider.GetRequiredService<Restaurant.BLL.Interfaces.IGuestAccessService>();
        var billingSessionService = scope.ServiceProvider.GetRequiredService<Restaurant.BLL.Interfaces.IBillingSessionService>();
        var customerId = Guid.NewGuid();

        await guestService.Join(session.TableSessionId, "0912345678", customerId, default);

        var sessionInfo = await billingSessionService.GetById(session.TableSessionId, default);
        Assert.NotNull(sessionInfo);
        Assert.Equal(customerId, sessionInfo.CustomerRef);
    }

    [Fact]
    public async Task VerifyReceiptAccessAllowsClosedSessionForSameGuestWhileBlockingOrderingAndWrongSession()
    {
        var session = await CreateGuestSession();
        using var scope = _restaurant.Services.CreateScope();
        var guestService = scope.ServiceProvider.GetRequiredService<Restaurant.BLL.Interfaces.IGuestAccessService>();
        var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();

        var joined = await guestService.Join(session.TableSessionId, "123", default);
        var openReceipt = await guestService.VerifyReceiptAccess(session.TableSessionId, joined.Token, default);
        Assert.Equal(session.RestaurantId, openReceipt.RestaurantId);
        Assert.Equal("Open", openReceipt.SessionStatus);

        // Simulate CloseAfterPayment: session closes and guest access is revoked at the exact same timestamp.
        var closedAt = DateTime.UtcNow;
        var storedAccess = await db.GuestAccesses.Include(x => x.TableSession).SingleAsync();
        storedAccess.TableSession.Status = "Closed";
        storedAccess.TableSession.ClosedAt = closedAt;
        storedAccess.RevokedAt = closedAt;
        await db.SaveChangesAsync();

        // Ordering access (GetMe) must remain blocked.
        var getMeError = await Assert.ThrowsAsync<Restaurant.Common.Exceptions.ManagementException>(
            () => guestService.GetMe(session.TableSessionId, joined.Token, default));
        Assert.Equal(401, getMeError.StatusCode);

        // Receipt access remains valid for this exact session.
        var closedReceipt = await guestService.VerifyReceiptAccess(session.TableSessionId, joined.Token, default);
        Assert.Equal(session.RestaurantId, closedReceipt.RestaurantId);
        Assert.Equal("Closed", closedReceipt.SessionStatus);
        Assert.NotNull(closedReceipt.ClosedAt);

        // Wrong session id must be rejected.
        var wrongSession = await Assert.ThrowsAsync<Restaurant.Common.Exceptions.ManagementException>(
            () => guestService.VerifyReceiptAccess(Guid.NewGuid(), joined.Token, default));
        Assert.Equal(401, wrongSession.StatusCode);

        // Pre-closure revocation must be rejected.
        storedAccess.RevokedAt = closedAt.AddMinutes(-5);
        await db.SaveChangesAsync();
        var preRevoked = await Assert.ThrowsAsync<Restaurant.Common.Exceptions.ManagementException>(
            () => guestService.VerifyReceiptAccess(session.TableSessionId, joined.Token, default));
        Assert.Equal(401, preRevoked.StatusCode);

        // Expired token must be rejected.
        storedAccess.RevokedAt = closedAt;
        storedAccess.ExpiredAt = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        var expired = await Assert.ThrowsAsync<Restaurant.Common.Exceptions.ManagementException>(
            () => guestService.VerifyReceiptAccess(session.TableSessionId, joined.Token, default));
        Assert.Equal(401, expired.StatusCode);
    }

    private async Task<TableSessionScanDto> CreateGuestSession()
    {
        var restaurant = await CreateRestaurant();
        var area = await CreateArea(restaurant.RestaurantId, "GUEST");
        var table = await CreateTable(area.AreaId);
        var qr = await Read<QrCreatedDto>(await _http.PostAsync($"/api/qr/tables/{table.TableId}", null), HttpStatusCode.Created);
        _http.DefaultRequestHeaders.Authorization = null;
        return await Read<TableSessionScanDto>(await Scan(qr.Token));
    }
}

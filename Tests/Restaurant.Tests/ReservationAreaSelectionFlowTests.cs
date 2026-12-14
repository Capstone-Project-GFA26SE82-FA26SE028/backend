using System.Net;
using System.Net.Http.Headers;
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
    public async Task CustomerCanRequestRestaurantWithNoAreas()
    {
        var restaurant = await CreateRestaurant();
        var pending = await CreateUnassignedReservation(restaurant.RestaurantId);

        Assert.Equal("Pending", pending.Status);
        Assert.Null(pending.RequestedAreaId);
        Assert.Empty(pending.AssignedTableIds);
        using var scope = _restaurant.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
        Assert.Empty(await db.Areas.ToListAsync());
        Assert.Null((await db.Reservations.SingleAsync()).RequestedAreaId);
        Assert.True(db.Model.FindEntityType(typeof(Reservation))!
            .FindProperty(nameof(Reservation.RequestedAreaId))!.IsNullable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaiterConfirmsAndChecksInWithoutAreasOrTables(bool legacyPayload)
    {
        var restaurant = await CreateRestaurant();
        var pending = await CreateUnassignedReservation(restaurant.RestaurantId, 12);
        using var customerConfirm = await _http.PostAsync($"/api/reservations/{pending.ReservationId}/confirm", null);
        Assert.Equal(HttpStatusCode.Forbidden, customerConfirm.StatusCode);
        using (var scope = _restaurant.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
            db.RestaurantStaffs.Add(new RestaurantStaff
            {
                RestaurantId = restaurant.RestaurantId,
                UserIdRef = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "waiter");
        var confirmPath = $"/api/reservations/{pending.ReservationId}/confirm";
        var response = legacyPayload
            ? await _http.PostAsJsonAsync(confirmPath, new { tableIds = new[] { Guid.NewGuid() } })
            : await _http.PostAsync(confirmPath, null);
        var confirmed = await Read<ReservationDto>(response);
        Assert.Equal("Confirmed", confirmed.Status);
        Assert.NotNull(confirmed.ConfirmedAt);
        Assert.NotNull(confirmed.ApprovedByRef);
        Assert.Null(confirmed.RequestedAreaId);
        Assert.Null(confirmed.AssignedAreaId);
        Assert.Empty(confirmed.AssignedTableIds);
        using var duplicate = await _http.PostAsync($"/api/reservations/{pending.ReservationId}/confirm", null);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var tomorrow = await _http.PutAsJsonAsync($"/api/reservations/{pending.ReservationId}", new
        {
            StartAt = pending.StartAt.AddDays(1).ToString("O")
        });
        Assert.Equal(HttpStatusCode.BadRequest, tomorrow.StatusCode);
        Assert.Contains("trong ngày", await tomorrow.Content.ReadAsStringAsync());
        var updated = await Read<ReservationDto>(await _http.PutAsJsonAsync($"/api/reservations/{pending.ReservationId}", new
        {
            StartAt = pending.StartAt.AddMinutes(30).ToString("O")
        }));
        Assert.Equal(pending.StartAt.AddMinutes(30), updated.StartAt);
        Assert.Empty(updated.AssignedTableIds);
        using var tableUpdate = await _http.PutAsJsonAsync($"/api/reservations/{pending.ReservationId}", new
        {
            StartAt = updated.StartAt.ToString("O"),
            TableIds = new[] { Guid.NewGuid() }
        });
        Assert.Equal(HttpStatusCode.BadRequest, tableUpdate.StatusCode);
        _reservationClock.Now = updated.StartAt.AddMinutes(-30);
        var arrived = await Read<ReservationDto>(await _http.PostAsync(
            $"/api/reservations/{pending.ReservationId}/check-in", null));
        Assert.Equal("CheckedIn", arrived.Status);
        Assert.Null(arrived.TableSessionId);
        using var verification = _restaurant.Services.CreateScope();
        var stored = verification.ServiceProvider.GetRequiredService<RestaurantDbContext>();
        Assert.Empty(await stored.Areas.ToListAsync());
        Assert.Empty(await stored.Tables.ToListAsync());
        Assert.Empty(await stored.TableSessions.ToListAsync());
        Assert.Empty((await stored.Reservations.Include(value => value.Tables).SingleAsync()).Tables);
    }

    [Fact]
    public async Task TimeOnlyUpdatePreservesLegacyAssignedTables()
    {
        var restaurant = await CreateRestaurant();
        var area = await CreateArea(restaurant.RestaurantId, "LEGACY");
        var table = await CreateTable(area.AreaId);
        var start = _reservationClock.Now.AddHours(1);
        var id = await SeedReservation("Confirmed", start, start.AddMinutes(30), table.TableId);
        using (var scope = _restaurant.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
            db.RestaurantStaffs.Add(new RestaurantStaff
            {
                RestaurantId = restaurant.RestaurantId,
                UserIdRef = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "waiter");
        var updated = await Read<ReservationDto>(await _http.PutAsJsonAsync($"/api/reservations/{id}", new
        {
            StartAt = start.AddMinutes(30).ToString("O")
        }));
        Assert.Equal(start.AddMinutes(30), updated.StartAt);
        Assert.Equal(area.AreaId, updated.RequestedAreaId);
        Assert.Equal(table.TableId, Assert.Single(updated.AssignedTableIds));
        await SeedReservation("Confirmed", start.AddHours(4), start.AddHours(4).AddMinutes(30), table.TableId);
        using var conflicting = await _http.PutAsJsonAsync($"/api/reservations/{id}", new
        {
            StartAt = start.AddHours(4).ToString("O")
        });
        Assert.Equal(HttpStatusCode.Conflict, conflicting.StatusCode);
        var preserved = await Read<ReservationDto>(await _http.GetAsync($"/api/reservations/{id}"));
        Assert.Equal(updated.StartAt, preserved.StartAt);
        Assert.Equal(table.TableId, Assert.Single(preserved.AssignedTableIds));
    }

    private async Task<ReservationDto> CreateUnassignedReservation(Guid restaurantId, int partySize = 2)
    {
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "customer");
        return await Read<ReservationDto>(await _http.PostAsJsonAsync("/api/reservations", new
        {
            RestaurantId = restaurantId,
            ContactName = "Khách đặt bàn",
            Phone = "0900000000",
            PartySize = partySize,
            StartAt = _reservationClock.Now.AddHours(1).ToString("O")
        }), HttpStatusCode.Created);
    }
}

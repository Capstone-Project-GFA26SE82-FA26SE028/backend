using System.Net;
using System.Net.Http.Headers;
using ApiGateway.DTOs.Restaurant;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Restaurant.BLL.Interfaces;
using Restaurant.DAL.Models;
using Xunit;

namespace Restaurant.Tests;

public sealed partial class GatewayFlowTests
{
    [Theory]
    [InlineData(899, HttpStatusCode.OK, "CheckedIn")]
    [InlineData(900, HttpStatusCode.Conflict, "NoShow")]
    [InlineData(901, HttpStatusCode.Conflict, "NoShow")]
    public async Task ArrivalDeadlineIsFifteenMinutesFromAppointment(int secondsLate, HttpStatusCode expected, string status)
    {
        var reservation = await ConfirmArrivalReservation();
        Assert.Equal(reservation.StartAt.AddMinutes(15), reservation.HoldUntil);
        Assert.Equal(reservation.StartAt.AddMinutes(120), reservation.EndAt);
        _reservationClock.Now = reservation.StartAt.AddSeconds(secondsLate);

        using var response = await _http.PostAsync($"/api/reservations/{reservation.ReservationId}/check-in", null);
        Assert.Equal(expected, response.StatusCode);
        var stored = await Read<ReservationDto>(await _http.GetAsync($"/api/reservations/{reservation.ReservationId}"));
        Assert.Equal(status, stored.Status);
        Assert.Empty(stored.AssignedTableIds);
        Assert.Null(stored.TableSessionId);
    }

    [Theory]
    [InlineData(899, 0, "Confirmed")]
    [InlineData(900, 1, "NoShow")]
    public async Task WorkerUsesTheSameArrivalDeadline(int secondsLate, int changes, string status)
    {
        var reservation = await ConfirmArrivalReservation();
        _reservationClock.Now = reservation.StartAt.AddSeconds(secondsLate);
        using var scope = _restaurant.Services.CreateScope();
        var worker = scope.ServiceProvider.GetRequiredService<IReservationExpirationService>();

        Assert.Equal(changes, await worker.Expire(CancellationToken.None));
        Assert.Equal(0, await worker.Expire(CancellationToken.None));
        var stored = await Read<ReservationDto>(await _http.GetAsync($"/api/reservations/{reservation.ReservationId}"));
        Assert.Equal(status, stored.Status);
    }

    [Fact]
    public async Task CheckedInGuestsCanContinueDiningBeyondEstimatedEndWithoutClosingTheirSession()
    {
        var reservation = await ConfirmArrivalReservation();
        _reservationClock.Now = reservation.StartAt.AddMinutes(14);
        await Read<ReservationDto>(await _http.PostAsync($"/api/reservations/{reservation.ReservationId}/check-in", null));
        var sessionId = Guid.NewGuid();
        using (var scope = _restaurant.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
            db.TableSessions.Add(new TableSession
            {
                TableSessionId = sessionId,
                ReservationId = reservation.ReservationId,
                PartySize = reservation.PartySize,
                Status = "Open",
                OpenedAt = _reservationClock.Now.UtcDateTime
            });
            await db.SaveChangesAsync();
        }

        _reservationClock.Now = reservation.EndAt.AddHours(1);
        using var verification = _restaurant.Services.CreateScope();
        Assert.Equal(0, await verification.ServiceProvider.GetRequiredService<IReservationExpirationService>().Expire(CancellationToken.None));
        var stored = verification.ServiceProvider.GetRequiredService<RestaurantDbContext>();
        Assert.Equal("CheckedIn", (await stored.Reservations.SingleAsync()).Status);
        var session = await stored.TableSessions.SingleAsync(value => value.TableSessionId == sessionId);
        Assert.Equal("Open", session.Status);
        Assert.Null(session.ClosedAt);
    }

    [Fact]
    public async Task PreviouslyStoredThirtyMinuteDeadlineIsPreserved()
    {
        var reservation = await ConfirmArrivalReservation();
        using (var scope = _restaurant.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
            var legacy = await db.Reservations.SingleAsync();
            legacy.HoldUntil = legacy.StartAt.AddMinutes(30);
            await db.SaveChangesAsync();
        }

        _reservationClock.Now = reservation.StartAt.AddMinutes(20);
        using var verification = _restaurant.Services.CreateScope();
        Assert.Equal(0, await verification.ServiceProvider.GetRequiredService<IReservationExpirationService>().Expire(CancellationToken.None));
        var arrived = await Read<ReservationDto>(await _http.PostAsync($"/api/reservations/{reservation.ReservationId}/check-in", null));
        Assert.Equal("CheckedIn", arrived.Status);
        Assert.Equal(reservation.StartAt.AddMinutes(30), arrived.HoldUntil);
    }

    [Fact]
    public async Task ConfirmationDoesNotReservePhysicalTablesForTheEstimatedDiningDuration()
    {
        var restaurant = await CreateRestaurant();
        var area = await CreateArea(restaurant.RestaurantId, "DINING");
        await CreateTable(area.AreaId);
        var reservation = await ConfirmArrivalReservation(restaurant.RestaurantId);
        var availability = await Read<ReservationAvailabilityDto>(await Availability(restaurant.RestaurantId, area.AreaId));

        Assert.True(availability.HasEnoughCapacity);
        Assert.All(availability.Tables, table => Assert.True(table.IsScheduleAvailable));
        Assert.Empty(reservation.AssignedTableIds);
    }

    private async Task<ReservationDto> ConfirmArrivalReservation(Guid? restaurantId = null)
    {
        var id = restaurantId ?? (await CreateRestaurant()).RestaurantId;
        var pending = await CreateUnassignedReservation(id);
        using (var scope = _restaurant.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
            db.RestaurantStaffs.Add(new RestaurantStaff
            {
                RestaurantId = id,
                UserIdRef = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "waiter");
        return await Read<ReservationDto>(await _http.PostAsync($"/api/reservations/{pending.ReservationId}/confirm", null));
    }
}

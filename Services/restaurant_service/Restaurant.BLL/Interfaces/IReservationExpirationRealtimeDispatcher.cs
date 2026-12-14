using Restaurant.Common.DTOs;

namespace Restaurant.BLL.Interfaces;

public interface IReservationExpirationRealtimeDispatcher
{
    Task DispatchAsync(IReadOnlyList<ReservationExpirationEvent> events, CancellationToken ct);
}

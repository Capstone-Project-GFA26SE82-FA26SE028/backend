namespace AI.Common.DTOs;

public sealed record RestaurantOpeningHour(DayOfWeek Day, TimeOnly OpenAt, TimeOnly CloseAt);

public sealed record RestaurantChatProfile(
    string Name,
    string Address,
    string Hotline,
    string TimeZone,
    IReadOnlyList<RestaurantOpeningHour> OpeningHours);

public sealed record RestaurantUtcOpeningWindow(DateTimeOffset OpensAtUtc, DateTimeOffset ClosesAtUtc);

public sealed record RestaurantChatContextDTO(
    DateTimeOffset UtcNow,
    DateTimeOffset? LocalNow,
    RestaurantChatProfile? Restaurant,
    bool? IsOpen,
    RestaurantUtcOpeningWindow? TodayOpeningWindowUtc = null);

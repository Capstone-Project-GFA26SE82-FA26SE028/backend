using System.Globalization;
using System.Text.RegularExpressions;
using AI.Common.DTOs;

namespace AI.BLL.Implements;

internal static class RestaurantChat
{
    private static readonly Regex ClockQuestion = Pattern(@"\b(?:hom nay (?:la )?(?:ngay (?:may|bao nhieu|gi)|thu may)|(?:bay gio|hien tai)(?: la)? (?:may gio|ngay may)|gio (?:utc|hien tai)|what(?: is|'s) (?:the (?:date|time)|today's date)|what (?:day is (?:it|today)|time is it))\b");
    private static readonly Regex SeasonQuestion = Pattern(@"\b(?:mua (?:gi|j|nao)(?: vay)?|what season is it)\b");
    private static readonly Regex HoursQuestion = Pattern(@"\b(?:gio (?:mo cua|dong cua|hoat dong)|lich mo cua|(?:mo cua|dong cua) (?:luc )?may gio|may gio (?:(?:quan|nha hang) )?(?:mo cua|dong cua)|opening hours|business hours|what time (?:do you|does (?:the )?restaurant) (?:open|close))\b");
    private static readonly Regex OpenQuestion = Pattern(@"\b(?:(?:quan|nha hang)(?: (?:minh|nay))? (?:dang |con )?(?:mo cua|phuc vu)(?: chua| khong)|(?:dang|con) mo cua (?:khong|chua)|(?:mo|dong) cua chua|(?:is (?:it|the restaurant)|are you) (?:still )?open)\b");
    private static readonly Regex TravelQuestion = Pattern(@"\b(?:bao nhieu (?:km|ki lo met|kilometers?)|(?:cach|xa) bao xa|(?:di|chay xe) (?:tu .+ )?den .+ mat bao lau|(?:chi|huong dan) duong|duong (?:di|den) (?:toi |den )?(?:quan|nha hang)|how far|directions to|how (?:do|can) i get to|how long (?:does it take|to get) to)\b");
    private static readonly Regex AddressQuestion = Pattern(@"\b(?:dia chi|(?:quan|nha hang)(?: (?:minh|nay|cua minh|cua ban))? (?:nam )?(?:o dau|cho nao|thuoc duong nao)|(?:quan|nha hang) (?:nam )?o (?:duong|quan|phuong) nao|vi tri (?:cua )?(?:quan|nha hang)|(?:restaurant )?address|where (?:are you|is the restaurant))\b");
    private static readonly Regex HotlineQuestion = Pattern(@"\b(?:hotline|so dien thoai (?:cua )?(?:quan|nha hang)|(?:restaurant )?phone number)\b");

    public static string? Fact(string question)
    {
        if (HoursQuestion.IsMatch(question))
        {
            return "hours";
        }

        if (OpenQuestion.IsMatch(question))
        {
            return "open";
        }

        if (TravelQuestion.IsMatch(question))
        {
            return "travel";
        }

        if (AddressQuestion.IsMatch(question))
        {
            return "address";
        }

        if (HotlineQuestion.IsMatch(question))
        {
            return "hotline";
        }

        if (ClockQuestion.IsMatch(question))
        {
            return "clock";
        }

        return SeasonQuestion.IsMatch(question) ? "season" : null;
    }

    public static RestaurantChatContextDTO Create(DateTimeOffset now, RestaurantChatProfile? restaurant)
    {
        var utc = now.ToUniversalTime();
        if (string.IsNullOrWhiteSpace(restaurant?.TimeZone))
        {
            return new RestaurantChatContextDTO(utc, null, restaurant, null);
        }

        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(restaurant.TimeZone);
            var local = TimeZoneInfo.ConvertTime(utc, zone);
            var time = TimeOnly.FromDateTime(local.DateTime);
            var today = restaurant.OpeningHours.FirstOrDefault(hour => hour.Day == local.DayOfWeek);
            bool? isOpen = restaurant.OpeningHours.Count == 0 ? null
                : today is not null && time >= today.OpenAt && time < today.CloseAt;
            return new RestaurantChatContextDTO(utc, local, restaurant, isOpen, ToUtcWindow(today, local, zone));
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return new RestaurantChatContextDTO(utc, null, restaurant, null);
        }
    }

    public static string Answer(string fact, RestaurantChatContextDTO context, string language, bool utcRequested, bool todayRequested)
    {
        var restaurant = context.Restaurant;
        var culture = CultureInfo.GetCultureInfo(language == "vi" ? "vi-VN" : "en-US");
        switch (fact)
        {
            case "clock":
                var local = !utcRequested && context.LocalNow.HasValue;
                var timestamp = local ? context.LocalNow!.Value : context.UtcNow;
                var zone = local ? restaurant!.TimeZone : "UTC";
                var formatted = timestamp.ToString("dddd, dd/MM/yyyy HH:mm", culture);
                return ChatText.Pick(language, $"It is {formatted} ({zone}).", $"Hiện tại là {formatted} ({zone}).");
            case "season":
                if (context.LocalNow is { } date)
                {
                    return ChatText.Pick(language,
                        $"The restaurant's local date is {date:dd/MM/yyyy}. I don't have verified information about the local season.",
                        $"Theo giờ địa phương của nhà hàng, hôm nay là ngày {date:dd/MM/yyyy}. Mình chưa có thông tin xác nhận về mùa tại khu vực này.");
                }

                return ChatText.Pick(language, "I don't have verified information about the local season.",
                    "Mình chưa có thông tin xác nhận về mùa tại khu vực này.");
            case "travel":
                var travelReply = ChatText.Pick(language,
                    "I don't have routing data to confirm the distance or travel time.",
                    "Mình chưa có dữ liệu tuyến đường để xác nhận khoảng cách hoặc thời gian di chuyển.");
                return string.IsNullOrWhiteSpace(restaurant?.Address)
                    ? travelReply
                    : $"{travelReply}\n{restaurant.Name} — {restaurant.Address}";
            case "address" when !string.IsNullOrWhiteSpace(restaurant?.Address):
                return $"{restaurant.Name} — {restaurant.Address}";
            case "hotline" when !string.IsNullOrWhiteSpace(restaurant?.Hotline):
                return $"{restaurant.Name} — {restaurant.Hotline}";
            case "open" when context.IsOpen is bool isOpen:
                return isOpen
                    ? ChatText.Pick(language, $"{restaurant!.Name} is open according to its published hours.", $"Theo lịch mở cửa, {restaurant!.Name} hiện đang mở cửa.")
                    : ChatText.Pick(language, $"{restaurant!.Name} is outside its published opening hours.", $"Theo lịch mở cửa, hiện tại {restaurant!.Name} đang ngoài giờ phục vụ.");
            case "hours" when utcRequested && context.TodayOpeningWindowUtc is { } window:
                return ChatText.Pick(language,
                    $"Today's opening hours in UTC are {window.OpensAtUtc:dd/MM/yyyy HH:mm}–{window.ClosesAtUtc:dd/MM/yyyy HH:mm} UTC.",
                    $"Khung giờ mở cửa hôm nay theo UTC là {window.OpensAtUtc:dd/MM/yyyy HH:mm}–{window.ClosesAtUtc:dd/MM/yyyy HH:mm} UTC.");
            case "hours" when utcRequested:
                return ChatText.Pick(language, "I couldn't verify an opening window in UTC for today.",
                    "Mình chưa xác nhận được khung giờ mở cửa hôm nay theo UTC.");
            case "hours" when todayRequested && context.LocalNow is { } localNow
                && restaurant is { OpeningHours.Count: > 0 }:
                var today = restaurant.OpeningHours.FirstOrDefault(hour => hour.Day == localNow.DayOfWeek);
                return today is not null
                    ? ChatText.Pick(language,
                        $"Today's opening hours are {today.OpenAt:HH:mm}–{today.CloseAt:HH:mm} ({restaurant.TimeZone}).",
                        $"Giờ mở cửa hôm nay là {today.OpenAt:HH:mm}–{today.CloseAt:HH:mm} ({restaurant.TimeZone}).")
                    : ChatText.Pick(language, "There are no published opening hours for today.",
                        "Hôm nay không có khung giờ mở cửa trong lịch của nhà hàng.");
            case "hours" when restaurant is { OpeningHours.Count: > 0 }:
                var days = restaurant.OpeningHours.OrderBy(hour => ((int)hour.Day + 6) % 7)
                    .Select(hour => $"{culture.DateTimeFormat.GetDayName(hour.Day)} {hour.OpenAt:HH:mm}–{hour.CloseAt:HH:mm}");
                var title = ChatText.Pick(language, $"Opening hours for {restaurant.Name} ({restaurant.TimeZone})",
                    $"Giờ mở cửa của {restaurant.Name} ({restaurant.TimeZone})");
                return title + "\n" + string.Join("\n", days);
            default:
                return ChatText.Pick(language, "I couldn't verify that restaurant information. Please ask a staff member.",
                    "Mình chưa xác nhận được thông tin này. Bạn vui lòng hỏi nhân viên nhé.");
        }
    }

    private static RestaurantUtcOpeningWindow? ToUtcWindow(RestaurantOpeningHour? today, DateTimeOffset local, TimeZoneInfo zone)
    {
        if (today is null)
        {
            return null;
        }

        var date = DateOnly.FromDateTime(local.DateTime);
        var opens = date.ToDateTime(today.OpenAt);
        var closes = date.ToDateTime(today.CloseAt);
        if (zone.IsInvalidTime(opens) || zone.IsInvalidTime(closes)
            || zone.IsAmbiguousTime(opens) || zone.IsAmbiguousTime(closes))
        {
            return null;
        }

        return new RestaurantUtcOpeningWindow(TimeZoneInfo.ConvertTimeToUtc(opens, zone), TimeZoneInfo.ConvertTimeToUtc(closes, zone));
    }

    private static Regex Pattern(string pattern)
    {
        return new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}

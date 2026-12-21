using System.Text.RegularExpressions;
using AI.Common.DTOs;

namespace AI.BLL.Implements;

internal static class ChatAnswer
{
    public static string Focus(string question)
    {
        if (Matches(question, "so sanh|chenh lech|compare|difference"))
        {
            return "compare";
        }

        if (Matches(question, "mo ta|gioi thieu|la mon gi|nhom mon|danh muc|huong vi|vi (?:nhu the nao|the nao|gi)|describe|description|category|tell me about|flavou?r|taste"))
        {
            return "description";
        }

        if (Matches(question, "gia|bao nhieu|price|cost|how much"))
        {
            return "price";
        }

        return ChatConversation.AsksItemFacts(question) ? "availability" : "general";
    }

    public static string Item(MenuItemDTO item, string language, string focus, decimal? budget, bool strict)
    {
        if (focus == "description")
        {
            var description = MenuDescription(item, language);
            var category = string.IsNullOrWhiteSpace(item.CategoryName) ? string.Empty
                : ChatText.Pick(language, $" Category: {ChatText.ItemLabel(item.CategoryName)}.", $" Nhóm món: {ChatText.ItemLabel(item.CategoryName)}.");
            return $"{ChatText.ItemLabel(item.ItemName)} — {description}{category}";
        }

        if (focus == "recommendation")
        {
            var price = item.Price.HasValue ? " — " + ChatText.Money(item.Price.Value, language) : string.Empty;
            var description = string.IsNullOrWhiteSpace(item.Description) ? string.Empty
                : " — " + item.Description.Replace('\r', ' ').Replace('\n', ' ').Trim()[..Math.Min(item.Description.Trim().Length, 160)];
            return ChatText.ItemLabel(item.ItemName) + price + description;
        }

        if (focus == "availability" && budget is null)
        {
            var price = item.Price.HasValue ? ChatText.Pick(language, " Listed price: ", " Giá niêm yết: ") + ChatText.Money(item.Price.Value, language) + "." : string.Empty;
            return ChatText.ItemLabel(item.ItemName) + ChatText.Pick(language,
                item.CanOrder ? ": Available to order." : ": Not currently available to order.",
                item.CanOrder ? " hiện có thể đặt." : " hiện không thể đặt.") + price;
        }

        return ChatText.Item(item, language, budget, strict);
    }

    public static string MenuDescription(MenuItemDTO item, string language)
    {
        return string.IsNullOrWhiteSpace(item.Description)
            ? ChatText.Pick(language, "The restaurant has not provided a description for this dish.", "Nhà hàng chưa bổ sung mô tả cho món này.")
            : ChatText.Pick(language, "Menu description: ", "Mô tả trên thực đơn: ")
                + item.Description.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    public static string Compare(IReadOnlyList<MenuItemDTO> items, string language)
    {
        if (items.Count != 2 || items.Any(item => !item.Price.HasValue))
        {
            return ChatText.Pick(language, "There are not enough verified prices to compare these dishes.", "Chưa đủ giá đã xác minh để so sánh hai món.");
        }

        var cheaper = items.OrderBy(item => item.Price).First();
        var other = items.First(item => item.ItemId != cheaper.ItemId);
        var difference = other.Price!.Value - cheaper.Price!.Value;
        return difference == 0 ? ChatText.Pick(language, "These dishes have the same listed base price.", "Hai món có cùng giá cơ bản trên thực đơn.")
            : ChatText.Pick(language,
                $"{ChatText.ItemLabel(cheaper.ItemName)} costs {ChatText.Money(difference, language)} less than {ChatText.ItemLabel(other.ItemName)}.",
                $"{ChatText.ItemLabel(cheaper.ItemName)} rẻ hơn {ChatText.ItemLabel(other.ItemName)} {ChatText.Money(difference, language)}.");
    }

    public static string? SmallTalk(string question)
    {
        return question.Trim().TrimEnd('.', '!', '?') switch
        {
            "xin chao" or "chao" => "vi:greeting",
            "hello" or "hi" or "hey" => "en:greeting",
            "cam on" or "cam on ban" => "vi:thanks",
            "thanks" or "thank you" => "en:thanks",
            _ => null
        };
    }

    private static bool Matches(string question, string pattern)
    {
        return Regex.IsMatch(question, $@"\b(?:{pattern})\b", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}

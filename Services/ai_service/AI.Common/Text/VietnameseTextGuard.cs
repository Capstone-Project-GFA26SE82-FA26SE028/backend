using System.Text.RegularExpressions;

namespace AI.Common.Text;

public static class VietnameseTextGuard
{
    private const string VietnameseDiacritics =
        "àáảãạăằắẳẵặâầấẩẫậèéẻẽẹêềếểễệìíỉĩịòóỏõọôồốổỗộơờớởỡợùúủũụưừứửữựỳýỷỹỵđ" +
        "ÀÁẢÃẠĂẰẮẲẴẶÂẦẤẨẪẬÈÉẺẼẸÊỀẾỂỄỆÌÍỈĨỊÒÓỎÕỌÔỒỐỔỖỘƠỜỚỞỠỢÙÚỦŨỤƯỪỨỬỮỰỲÝỶỸỴĐ";

    private static readonly HashSet<string> EnglishProseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "from", "this", "that", "these", "those",
        "experience", "enjoy", "delicious", "fresh", "served", "traditional",
        "balanced", "refreshing", "authentic", "perfect", "richness", "flavor",
        "flavors", "taste", "tasty", "recommend", "recommended", "suggest",
        "suggested", "would", "you", "your", "our", "dish", "dishes", "meal",
        "meals", "drink", "drinks", "choice", "choices", "available", "please",
        "sorry", "hello", "welcome", "price", "order", "try", "made", "over",
        "ice", "kick", "bold", "smooth", "crispy", "tender", "savory", "sweet",
        "spicy", "flavorful", "pasteurized", "milk", "caffeine", "coffee",
        "classic", "style", "signature", "revenue", "peak", "hours", "customers",
        "sales", "summary", "insights", "staffing", "kitchen", "however",
        "therefore", "overall", "during", "between", "based", "into", "have",
        "has", "are", "was", "were", "will", "should", "could", "great", "best",
        "light", "warm", "chilled", "pairs", "well", "accompaniment", "option"
    };

    private static readonly Regex AsciiWordPattern = new(
        @"\b[A-Za-z]{2,}\b",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    public static bool IsVietnameseText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (ContainsNonVietnameseScript(trimmed))
        {
            return false;
        }

        var diacriticCount = CountVietnameseDiacritics(trimmed);
        var asciiWords = AsciiWordPattern.Matches(trimmed);
        var englishHits = 0;

        foreach (Match match in asciiWords)
        {
            if (EnglishProseWords.Contains(match.Value))
            {
                englishHits++;
            }
        }

        if (englishHits >= 2)
        {
            return false;
        }

        if (diacriticCount == 0)
        {
            if (englishHits >= 1)
            {
                return false;
            }

            if (asciiWords.Count >= 3)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsVietnameseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        var trimmed = tag.Trim();
        if (!IsVietnameseText(trimmed))
        {
            return false;
        }

        var diacriticCount = CountVietnameseDiacritics(trimmed);
        var asciiWords = AsciiWordPattern.Matches(trimmed);
        if (diacriticCount == 0 && asciiWords.Count >= 2)
        {
            return false;
        }

        return true;
    }

    private static bool ContainsNonVietnameseScript(string value)
    {
        foreach (var ch in value)
        {
            if ((ch >= '\u3040' && ch <= '\u30FF')
                || (ch >= '\u3400' && ch <= '\u4DBF')
                || (ch >= '\u4E00' && ch <= '\u9FFF')
                || (ch >= '\uAC00' && ch <= '\uD7AF')
                || (ch >= '\u0400' && ch <= '\u04FF'))
            {
                return true;
            }
        }

        return false;
    }

    private static int CountVietnameseDiacritics(string value)
    {
        var count = 0;
        foreach (var ch in value)
        {
            if (VietnameseDiacritics.Contains(ch))
            {
                count++;
            }
        }

        return count;
    }
}

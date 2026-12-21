using System.Text.RegularExpressions;

namespace AI.BLL.Implements;

internal static class ChatQuestionExamples
{
    private static readonly Regex ExampleLine = new(@"^[0-9]+\. (.+)$", RegexOptions.CultureInvariant);
    private static readonly Regex Words = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);
    private static readonly Regex PoliteEnding = new(@"(?: (?:nhe|nha|a|voi|please))+$", RegexOptions.CultureInvariant);
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Examples = new(Load);

    public static string? Guidance(string question)
    {
        var normalized = Normalize(question);
        return Examples.Value.GetValueOrDefault(normalized)
            ?? Examples.Value.GetValueOrDefault(PoliteEnding.Replace(normalized, string.Empty));
    }

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var stream = typeof(ChatQuestionExamples).Assembly.GetManifestResourceStream("AI.Chat.QuestionExamples")
            ?? throw new InvalidOperationException("Chat question examples are missing from the application.");
        using var reader = new StreamReader(stream);
        var examples = new Dictionary<string, string>(StringComparer.Ordinal);
        string? guidance = null;
        var inGroup = false;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inGroup = true;
                guidance = null;
            }
            else if (inGroup && !string.IsNullOrWhiteSpace(line))
            {
                if (guidance is null)
                {
                    guidance = line;
                    continue;
                }

                var example = ExampleLine.Match(line);
                if (example.Success)
                {
                    var normalized = Normalize(example.Groups[1].Value);
                    examples[normalized] = guidance;
                    examples.TryAdd(PoliteEnding.Replace(normalized, string.Empty), guidance);
                }
            }
        }

        return examples;
    }

    private static string Normalize(string question)
    {
        return string.Join(" ", Words.Matches(ChatConversation.Fold(question)).Select(match => match.Value));
    }
}

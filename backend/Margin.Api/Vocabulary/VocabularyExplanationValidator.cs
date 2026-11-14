using System.Text.Json;
using System.Text.RegularExpressions;

namespace Margin.Api.Vocabulary;

public static class VocabularyExplanationValidator
{
    public static VocabularyAiOutput Parse(string json, string selectedText, string sourceSentence)
    {
        VocabularyAiOutput? result;
        try
        {
            result = JsonSerializer.Deserialize<VocabularyAiOutput>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The explanation service returned malformed structured output.", exception);
        }
        if (result is null) throw new InvalidDataException("The explanation service returned an empty result.");
        if (result.Status == "insufficientContext")
        {
            if (string.IsNullOrWhiteSpace(result.Reason) || result.Reason.Length > 500)
                throw new InvalidDataException("The insufficient-context response is not valid.");
            return result;
        }
        if (result.Status != "explained") throw new InvalidDataException("The explanation status is not recognized.");
        Validate(result.ContextualMeaning, 400, "contextual meaning");
        Validate(result.PlainEnglishExplanation, 1200, "plain-English explanation");
        if (Regex.IsMatch(result.PlainEnglishExplanation!, @"\bexamples?\s*(?:(?:1|2|one|two)\s*)?:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException("The plain-English explanation must not contain example labels.");
        if (result.Examples is null || result.Examples.Count != 2) throw new InvalidDataException("Exactly two examples are required.");
        foreach (var example in result.Examples) Validate(example, 1200, "example");
        if (result.Examples.Any(example => !VocabularyTargetMatcher.ContainsTarget(example, selectedText)))
            throw new InvalidDataException("Each example must use the selected word or phrase, or a recognizable inflected form, as a complete word expression.");
        if (AreNearDuplicates(result.Examples[0], result.Examples[1])
            || result.Examples.Any(example => AreNearDuplicates(example, sourceSentence)))
            throw new InvalidDataException("Examples must be distinct and newly written.");
        var normalizedExplanation = NormalizeForComparison(result.PlainEnglishExplanation!);
        if (result.Examples.Any(example =>
            {
                var normalizedExample = NormalizeForComparison(example);
                return normalizedExample.Length >= 12 && normalizedExplanation.Contains(normalizedExample, StringComparison.Ordinal);
            }))
            throw new InvalidDataException("Examples must appear only in the examples fields, not in the plain-English explanation.");
        return result;
    }

    private static void Validate(string? value, int max, string field)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > max)
            throw new InvalidDataException($"The {field} is missing or too long.");
    }

    private static string NormalizeForComparison(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static bool AreNearDuplicates(string first, string second)
    {
        var left = VocabularyTargetMatcher.Words(first);
        var right = VocabularyTargetMatcher.Words(second);
        if (left.Count == 0 || right.Count == 0) return false;
        if (string.Equals(string.Concat(left), string.Concat(right), StringComparison.Ordinal)) return true;
        if (Math.Min(left.Count, right.Count) < 4) return false;
        var remaining = right.GroupBy(word => word).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var shared = 0;
        foreach (var word in left)
            if (remaining.TryGetValue(word, out var count) && count > 0)
            {
                shared++;
                remaining[word] = count - 1;
            }
        return 2d * shared / (left.Count + right.Count) >= .8;
    }
}

using System.Text.RegularExpressions;

namespace Margin.Api.Pdf;

public static partial class ParagraphReconstructor
{
    public static IReadOnlyList<string> Reconstruct(string pageText, ISet<string>? repeatedMargins = null)
    {
        var lines = pageText.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(x => MultiSpace().Replace(x.Trim(), " "))
            .Where(x => repeatedMargins is null || !repeatedMargins.Contains(NormalizeMargin(x)))
            .ToList();

        var paragraphs = new List<string>();
        var current = new List<string>();

        void Flush()
        {
            if (current.Count == 0) return;
            var value = current[0];
            for (var i = 1; i < current.Count; i++)
            {
                var next = current[i];
                if (value.EndsWith('-') && next.Length > 0 && char.IsLower(next[0]))
                    value = value[..^1] + next;
                else
                    value += " " + next;
            }
            value = MultiSpace().Replace(value.Trim(), " ");
            if (value.Length > 0) paragraphs.Add(value);
            current.Clear();
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                Flush();
                continue;
            }

            if (current.Count > 0 && LooksLikeHeading(line)) Flush();
            current.Add(line);
            if (LooksLikeHeading(line) || EndsParagraph(line)) Flush();
        }
        Flush();
        return paragraphs;
    }

    public static string NormalizeMargin(string value) => Digits().Replace(MultiSpace().Replace(value.Trim().ToLowerInvariant(), " "), "#");

    private static bool LooksLikeHeading(string value) => value.Length is > 1 and < 100 &&
        (!value.EndsWith('.') && value.Count(char.IsLetter) > 2 && (value.All(c => !char.IsLetter(c) || char.IsUpper(c)) || TitleLike().IsMatch(value)));

    private static bool EndsParagraph(string value) => value.Length > 80 && SentenceEnd().IsMatch(value);

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpace();
    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
    [GeneratedRegex("[.!?][\\\"”’)]?$")]
    private static partial Regex SentenceEnd();
    [GeneratedRegex(@"^(Chapter|Part|Introduction|Conclusion|Preface|Prologue|Epilogue)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TitleLike();
}

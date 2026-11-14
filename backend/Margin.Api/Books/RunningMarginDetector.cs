using System.Text;
using System.Text.RegularExpressions;
using Margin.Api.Domain;

namespace Margin.Api.Books;

public static partial class RunningMarginDetector
{
    public static IReadOnlySet<Guid> Detect(IReadOnlyList<Paragraph> paragraphs)
    {
        if (paragraphs.Count == 0) return new HashSet<Guid>();

        var pageGroups = paragraphs.GroupBy(x => x.PageNumber).OrderBy(x => x.Key).ToList();
        if (pageGroups.Count < 3) return new HashSet<Guid>();

        var occurrences = new List<MarginOccurrence>();
        foreach (var page in pageGroups)
        {
            var ordered = page.OrderBy(x => x.PageParagraphIndex).ToList();
            AddOccurrence(occurrences, ordered[0], MarginPosition.Top);
            if (ordered.Count > 1 && IsMarginNoise(ordered[0].Text))
                AddOccurrence(occurrences, ordered[1], MarginPosition.Top);

            AddOccurrence(occurrences, ordered[^1], MarginPosition.Bottom);
            if (ordered.Count > 1 && IsMarginNoise(ordered[^1].Text))
                AddOccurrence(occurrences, ordered[^2], MarginPosition.Bottom);
        }

        var clusters = new List<MarginCluster>();
        foreach (var occurrence in occurrences.OrderBy(x => x.Paragraph.PageNumber).ThenBy(x => x.Position))
        {
            var cluster = clusters
                .Where(x => x.Position == occurrence.Position)
                .OrderByDescending(x => x.BestSimilarity(occurrence.NormalizedText))
                .FirstOrDefault(x => x.BestSimilarity(occurrence.NormalizedText) >= .68);
            if (cluster is null)
            {
                cluster = new MarginCluster(occurrence.Position);
                clusters.Add(cluster);
            }
            cluster.Add(occurrence);
        }

        // A running margin can belong to a short section near the end of a long book,
        // so a whole-document percentage would miss it. Position plus recurrence on
        // three distinct pages is the confidence signal; page span prevents duplicates
        // on one page from qualifying.
        const int recurrenceThreshold = 3;
        return clusters
            .Where(cluster => cluster.DistinctPageCount >= recurrenceThreshold)
            .Where(cluster => cluster.PageSpan >= recurrenceThreshold - 1)
            .SelectMany(cluster => cluster.Occurrences)
            .Select(occurrence => occurrence.Paragraph.Id)
            .ToHashSet();
    }

    private static void AddOccurrence(ICollection<MarginOccurrence> occurrences, Paragraph paragraph, MarginPosition position)
    {
        if (paragraph.Text.Length is < 3 or > 140) return;
        var normalized = Normalize(paragraph.Text);
        if (normalized.Length < 8) return;
        occurrences.Add(new MarginOccurrence(paragraph, position, normalized));
    }

    private static bool IsMarginNoise(string value) => value.Count(char.IsLetter) < 4 || Normalize(value).Length < 8;

    public static string Normalize(string value)
    {
        var lower = value.ToLowerInvariant();
        lower = PageNumberToken().Replace(lower, " ");
        var builder = new StringBuilder(lower.Length);
        foreach (var character in lower)
        {
            if (char.IsLetter(character)) builder.Append(character);
        }
        return builder.ToString();
    }

    private static double Similarity(string left, string right)
    {
        if (left == right) return 1;
        if (left.Length == 0 || right.Length == 0) return 0;
        var longer = Math.Max(left.Length, right.Length);
        if (Math.Abs(left.Length - right.Length) > Math.Max(4, longer * .45)) return 0;

        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[right.Length + 1];
        for (var row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                var substitution = previous[column - 1] + (left[row - 1] == right[column - 1] ? 0 : 1);
                current[column] = Math.Min(Math.Min(previous[column] + 1, current[column - 1] + 1), substitution);
            }
            (previous, current) = (current, previous);
        }
        return 1d - (double)previous[right.Length] / longer;
    }

    private enum MarginPosition { Top, Bottom }
    private sealed record MarginOccurrence(Paragraph Paragraph, MarginPosition Position, string NormalizedText);

    private sealed class MarginCluster(MarginPosition position)
    {
        public MarginPosition Position { get; } = position;
        public List<MarginOccurrence> Occurrences { get; } = [];
        public int DistinctPageCount => Occurrences.Select(x => x.Paragraph.PageNumber).Distinct().Count();
        public int PageSpan => Occurrences.Count == 0 ? 0 : Occurrences.Max(x => x.Paragraph.PageNumber) - Occurrences.Min(x => x.Paragraph.PageNumber);

        public void Add(MarginOccurrence occurrence)
        {
            if (Occurrences.Any(x => x.Paragraph.PageNumber == occurrence.Paragraph.PageNumber)) return;
            Occurrences.Add(occurrence);
        }

        public double BestSimilarity(string normalized) => Occurrences.Count == 0
            ? 0
            : Occurrences.Max(x => Similarity(x.NormalizedText, normalized));
    }

    [GeneratedRegex(@"(?<!\p{L})\d+[a-z]?(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex PageNumberToken();
}

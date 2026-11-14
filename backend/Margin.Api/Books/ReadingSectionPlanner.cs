using Margin.Api.Domain;

namespace Margin.Api.Books;

public static class ReadingSectionPlanner
{
    public const int TargetWords = 2000;
    private const int ShortRemainderWords = 700;

    public static IReadOnlyList<ReadingSectionProposalDto> Create(IReadOnlyList<Paragraph> source)
    {
        var paragraphs = source.OrderBy(x => x.ReadingOrder).ToList();
        if (paragraphs.Count == 0) return [];

        var ranges = new List<(int Start, int End, int Words)>();
        var start = 0;
        var words = 0;
        for (var index = 0; index < paragraphs.Count; index++)
        {
            var paragraphWords = CountWords(paragraphs[index].Text);
            if (words > 0 && paragraphWords > TargetWords)
            {
                ranges.Add((start, index - 1, words));
                start = index;
                words = 0;
            }
            words += paragraphWords;
            if (words >= TargetWords)
            {
                ranges.Add((start, index, words));
                start = index + 1;
                words = 0;
            }
        }
        if (start < paragraphs.Count) ranges.Add((start, paragraphs.Count - 1, words));

        if (ranges.Count > 1 && ranges[^1].Words < ShortRemainderWords)
        {
            var previous = ranges[^2];
            var remainder = ranges[^1];
            ranges[^2] = (previous.Start, remainder.End, previous.Words + remainder.Words);
            ranges.RemoveAt(ranges.Count - 1);
        }

        return ranges.Select((range, index) => new ReadingSectionProposalDto(
            $"Reading section {index + 1}",
            paragraphs[range.Start].Id,
            paragraphs[range.Start].ReadingOrder,
            paragraphs[range.End].ReadingOrder,
            range.Words,
            paragraphs[range.Start].PageNumber,
            paragraphs[range.End].PageNumber)).ToList();
    }

    private static int CountWords(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}

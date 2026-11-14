using Margin.Api.Domain;

namespace Margin.Api.Books;

public static class ChapterMapBuilder
{
    public static IReadOnlyList<Chapter> Build(Guid bookId, IReadOnlyList<Paragraph> paragraphs, IReadOnlyList<ChapterBoundaryRequest> requestedBoundaries)
    {
        if (paragraphs.Count == 0) throw new ArgumentException("The book has no paragraphs.", nameof(paragraphs));
        if (requestedBoundaries.Count == 0) throw new ArgumentException("At least one chapter boundary is required.", nameof(requestedBoundaries));
        if (!requestedBoundaries.Any(x => x.Kind == ReadingSectionKind.Chapter)) throw new ArgumentException("Contents must include at least one chapter.", nameof(requestedBoundaries));
        var paragraphById = paragraphs.ToDictionary(x => x.Id);
        if (requestedBoundaries.Any(x => !paragraphById.ContainsKey(x.StartParagraphId))) throw new ArgumentException("Every boundary must reference a paragraph in this book.", nameof(requestedBoundaries));
        if (requestedBoundaries.Select(x => x.StartParagraphId).Distinct().Count() != requestedBoundaries.Count) throw new ArgumentException("Chapter boundaries must be unique.", nameof(requestedBoundaries));

        var boundaries = requestedBoundaries.OrderBy(x => paragraphById[x.StartParagraphId].ReadingOrder).ToList();
        if (boundaries.Any(x => x.HierarchyLevel is < 0 or > 12)) throw new ArgumentException("Hierarchy levels must be between 0 and 12.", nameof(requestedBoundaries));
        var chapters = new List<Chapter>();
        var order = 0;
        var firstChapterStart = paragraphById[boundaries[0].StartParagraphId];
        if (firstChapterStart.ReadingOrder > paragraphs[0].ReadingOrder)
        {
            chapters.Add(new Chapter
            {
                Id = BookProcessingService.ChapterId(bookId, paragraphs[0].Id), BookId = bookId, Order = order++,
                Title = "Front matter", IsFrontMatter = true, StartParagraphId = paragraphs[0].Id,
                Kind = ReadingSectionKind.FrontMatter, HierarchyLevel = 0,
                StartReadingOrder = paragraphs[0].ReadingOrder, EndReadingOrder = firstChapterStart.ReadingOrder - 1
            });
        }

        var activeParts = new List<(int Level, string Title)>();
        for (var i = 0; i < boundaries.Count; i++)
        {
            var start = paragraphById[boundaries[i].StartParagraphId];
            var requestedTitle = boundaries[i].Title.Trim();
            var kind = boundaries[i].Kind;
            activeParts.RemoveAll(x => x.Level >= boundaries[i].HierarchyLevel);
            var parentTitle = kind == ReadingSectionKind.Part
                ? activeParts.OrderByDescending(x => x.Level).Select(x => x.Title).FirstOrDefault()
                : activeParts.OrderByDescending(x => x.Level).Select(x => x.Title).FirstOrDefault();
            var title = string.IsNullOrWhiteSpace(requestedTitle) ? DefaultTitle(kind, i + 1) : requestedTitle[..Math.Min(300, requestedTitle.Length)];
            chapters.Add(new Chapter
            {
                Id = BookProcessingService.ChapterId(bookId, start.Id), BookId = bookId, Order = order++, IsFrontMatter = kind == ReadingSectionKind.FrontMatter,
                Kind = kind, HierarchyLevel = boundaries[i].HierarchyLevel, ParentSectionTitle = parentTitle, Title = title,
                StartParagraphId = start.Id, StartReadingOrder = start.ReadingOrder,
                EndReadingOrder = i + 1 < boundaries.Count ? paragraphById[boundaries[i + 1].StartParagraphId].ReadingOrder - 1 : paragraphs[^1].ReadingOrder
            });
            if (kind == ReadingSectionKind.Part) activeParts.Add((boundaries[i].HierarchyLevel, title));
        }
        return chapters;
    }

    private static string DefaultTitle(ReadingSectionKind kind, int number) => kind switch
    {
        ReadingSectionKind.FrontMatter => "Front matter",
        ReadingSectionKind.Part => $"Part {number}",
        ReadingSectionKind.BackMatter => "Back matter",
        _ => $"Chapter {number}"
    };
}

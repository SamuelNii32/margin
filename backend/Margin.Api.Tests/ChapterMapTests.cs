using Margin.Api.Books;
using Margin.Api.Domain;

namespace Margin.Api.Tests;

public sealed class ChapterMapTests
{
    [Fact]
    public void A_late_first_chapter_preserves_earlier_paragraphs_as_front_matter()
    {
        var bookId = Guid.NewGuid();
        var paragraphs = Enumerable.Range(0, 8).Select(order => Paragraph(bookId, order, order / 2 + 1)).ToList();

        var chapters = ChapterMapBuilder.Build(bookId, paragraphs,
        [
            new ChapterBoundaryRequest("First actual chapter", paragraphs[3].Id),
            new ChapterBoundaryRequest("Second chapter", paragraphs[6].Id)
        ]);

        Assert.Equal(3, chapters.Count);
        Assert.True(chapters[0].IsFrontMatter);
        Assert.Equal((0, 2), (chapters[0].StartReadingOrder, chapters[0].EndReadingOrder));
        Assert.False(chapters[1].IsFrontMatter);
        Assert.Equal((3, 5), (chapters[1].StartReadingOrder, chapters[1].EndReadingOrder));
        Assert.Equal((6, 7), (chapters[2].StartReadingOrder, chapters[2].EndReadingOrder));
    }

    [Fact]
    public void A_chapter_may_still_begin_at_the_first_paragraph_without_front_matter()
    {
        var bookId = Guid.NewGuid();
        var paragraphs = Enumerable.Range(0, 3).Select(order => Paragraph(bookId, order, 1)).ToList();

        var chapters = ChapterMapBuilder.Build(bookId, paragraphs, [new ChapterBoundaryRequest("Opening", paragraphs[0].Id)]);

        Assert.Single(chapters);
        Assert.False(chapters[0].IsFrontMatter);
        Assert.Equal(0, chapters[0].StartReadingOrder);
    }

    [Fact]
    public void Rejects_boundaries_from_another_book()
    {
        var bookId = Guid.NewGuid();
        var paragraphs = new[] { Paragraph(bookId, 0, 1) };

        Assert.Throws<ArgumentException>(() => ChapterMapBuilder.Build(bookId, paragraphs, [new ChapterBoundaryRequest("Wrong", Guid.NewGuid())]));
    }

    [Fact]
    public void Typed_reading_map_has_no_gaps_overlaps_or_content_loss()
    {
        var bookId = Guid.NewGuid();
        var paragraphs = Enumerable.Range(0, 12).Select(order => Paragraph(bookId, order, order / 2 + 1)).ToList();
        var chapters = ChapterMapBuilder.Build(bookId, paragraphs,
        [
            new ChapterBoundaryRequest("Opening pages", paragraphs[0].Id, ReadingSectionKind.FrontMatter, 0),
            new ChapterBoundaryRequest("First section", paragraphs[2].Id, ReadingSectionKind.Part, 0),
            new ChapterBoundaryRequest("An unnumbered chapter", paragraphs[3].Id, ReadingSectionKind.Chapter, 1),
            new ChapterBoundaryRequest("Another chapter", paragraphs[7].Id, ReadingSectionKind.Chapter, 1),
            new ChapterBoundaryRequest("Reference material", paragraphs[10].Id, ReadingSectionKind.BackMatter, 0)
        ]);

        var covered = chapters.SelectMany(chapter => Enumerable.Range(chapter.StartReadingOrder, chapter.EndReadingOrder - chapter.StartReadingOrder + 1)).ToList();
        Assert.Equal(Enumerable.Range(0, 12), covered);
        Assert.Equal(covered.Count, covered.Distinct().Count());
        Assert.Equal("First section", chapters[2].ParentSectionTitle);
        Assert.Equal("First section", chapters[3].ParentSectionTitle);
        Assert.Null(chapters[4].ParentSectionTitle);
        Assert.Equal(ReadingSectionKind.BackMatter, chapters[4].Kind);

        var mapped = chapters.Select(chapter => BookQueries.MapChapter(chapter, paragraphs)).ToList();
        Assert.Equal(new[] { 1, 2, 2, 4, 6 }, mapped.Select(x => x.StartPage));
        Assert.Equal(new[] { 1, 2, 4, 5, 6 }, mapped.Select(x => x.EndPage));
    }

    [Fact]
    public void Section_entries_are_not_classified_as_learning_chapters()
    {
        var bookId = Guid.NewGuid();
        var paragraphs = Enumerable.Range(0, 4).Select(order => Paragraph(bookId, order, order + 1)).ToList();

        var chapters = ChapterMapBuilder.Build(bookId, paragraphs,
        [
            new ChapterBoundaryRequest("A section", paragraphs[0].Id, ReadingSectionKind.Part, 0),
            new ChapterBoundaryRequest("Its chapter", paragraphs[1].Id, ReadingSectionKind.Chapter, 1)
        ]);

        Assert.Equal(ReadingSectionKind.Part, chapters[0].Kind);
        Assert.False(chapters[0].IsFrontMatter);
        Assert.Single(chapters, x => x.Kind == ReadingSectionKind.Chapter);
    }

    private static Paragraph Paragraph(Guid bookId, int order, int page) => new()
    {
        Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = order, PageNumber = page,
        PageParagraphIndex = order, Text = $"Paragraph {order}"
    };
}

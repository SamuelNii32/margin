using Margin.Api.Books;
using Margin.Api.Domain;

namespace Margin.Api.Tests;

public sealed class ReadingSectionPlannerTests
{
    [Fact]
    public void Creates_deterministic_sections_covering_every_paragraph_once()
    {
        var paragraphs = CreateParagraphs([900, 900, 400, 1000, 1000, 300]);

        var first = ReadingSectionPlanner.Create(paragraphs);
        var second = ReadingSectionPlanner.Create(paragraphs);

        Assert.Equal(first, second);
        Assert.Equal(new[] { 2200, 2300 }, first.Select(x => x.ApproximateWordCount));
        Assert.Equal(paragraphs[0].Id, first[0].StartParagraphId);
        Assert.Equal(paragraphs[0].ReadingOrder, first[0].StartReadingOrder);
        Assert.Equal(paragraphs[^1].ReadingOrder, first[^1].EndReadingOrder);
        for (var index = 1; index < first.Count; index++)
            Assert.Equal(first[index - 1].EndReadingOrder + 1, first[index].StartReadingOrder);
    }

    [Fact]
    public void Keeps_an_oversized_paragraph_intact_and_merges_a_short_final_remainder()
    {
        var paragraphs = CreateParagraphs([500, 2500, 400]);

        var sections = ReadingSectionPlanner.Create(paragraphs);

        Assert.Equal(2, sections.Count);
        Assert.Equal(500, sections[0].ApproximateWordCount);
        Assert.Equal(2900, sections[1].ApproximateWordCount);
        Assert.Equal(paragraphs[1].Id, sections[1].StartParagraphId);
    }

    private static List<Paragraph> CreateParagraphs(int[] wordCounts) => wordCounts.Select((count, index) => new Paragraph
    {
        Id = Guid.NewGuid(), BookId = Guid.NewGuid(), ReadingOrder = index, PageNumber = index + 3,
        PageParagraphIndex = 0, Text = string.Join(' ', Enumerable.Repeat("word", count))
    }).ToList();
}

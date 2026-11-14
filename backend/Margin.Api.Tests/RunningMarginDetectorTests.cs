using Margin.Api.Books;
using Margin.Api.Domain;

namespace Margin.Api.Tests;

public sealed class RunningMarginDetectorTests
{
    [Fact]
    public void Repeated_numbered_headers_and_footers_are_margin_evidence()
    {
        var fixture = Pages(8, page => ($"{page * 2} A PRACTICAL HANDBOOK", $"Printed for private circulation {page}"));

        var detected = RunningMarginDetector.Detect(fixture.Paragraphs);

        Assert.All(fixture.Headers, paragraph => Assert.Contains(paragraph.Id, detected));
        Assert.All(fixture.Footers, paragraph => Assert.Contains(paragraph.Id, detected));
        Assert.All(fixture.Body, paragraph => Assert.DoesNotContain(paragraph.Id, detected));
    }

    [Fact]
    public void Alternating_running_headers_form_independent_recurring_groups()
    {
        var fixture = Pages(8, page => page % 2 == 0
            ? ($"{page} THE BOOK TITLE", $"Footer {page}")
            : ($"THE AUTHOR NAME {page}", $"Footer {page}"));

        var detected = RunningMarginDetector.Detect(fixture.Paragraphs);

        Assert.All(fixture.Headers, paragraph => Assert.Contains(paragraph.Id, detected));
    }

    [Fact]
    public void Minor_ocr_variations_still_identify_the_repeated_header()
    {
        var variants = new[]
        {
            "11 LIFE OF DR. FRANKLIN", "LIFE OP DR. FRANKLIN 13", "15 LIFE OF DR. FRANKUN",
            "LIFE OF DR. FRANKLFN 17", "19 LITE OF DR. FRANKLIN", "LIFE OF DR FRANKLIN 21"
        };
        var fixture = Pages(variants.Length, page => (variants[page - 1], $"Footer {page}"));

        var detected = RunningMarginDetector.Detect(fixture.Paragraphs);

        Assert.All(fixture.Headers, paragraph => Assert.Contains(paragraph.Id, detected));
    }

    [Fact]
    public void Running_headers_are_not_candidates_but_a_genuine_chapter_heading_is_preserved()
    {
        var fixture = Pages(8, page => ($"{page * 2} A PRACTICAL HANDBOOK", $"Footer {page}"), chapterPage: 4);
        var margins = RunningMarginDetector.Detect(fixture.Paragraphs);
        var candidates = new ChapterCandidateDetector().Detect(fixture.Paragraphs, [], margins);

        Assert.DoesNotContain(candidates, candidate => fixture.Headers.Any(header => header.Id == candidate.StartParagraphId));
        Assert.Contains(candidates, candidate => candidate.Title == "CHAPTER 2 A GENUINE OPENING"
            && candidate.SuggestedKind == ReadingSectionKind.Chapter
            && candidate.Recommended);
    }

    [Fact]
    public void Repeated_headers_do_not_prevent_distributed_unnumbered_chapters()
    {
        var titles = new Dictionary<int, string> { [2] = "FIRST LIGHT", [6] = "DEEP WATER", [10] = "HOMEWARD" };
        var fixture = Pages(12, page => page % 2 == 0
            ? ($"{page} A COLLECTION OF ESSAYS", $"Footer {page}")
            : ($"THE AUTHOR {page}", $"Footer {page}"), chapterTitles: titles);
        var margins = RunningMarginDetector.Detect(fixture.Paragraphs);

        var candidates = new ChapterCandidateDetector().Detect(fixture.Paragraphs, [], margins);

        Assert.All(titles.Values, title => Assert.Contains(candidates, candidate => candidate.Title == title
            && candidate.SuggestedKind == ReadingSectionKind.Chapter
            && candidate.Recommended));
        Assert.DoesNotContain(candidates, candidate => fixture.Headers.Any(header => header.Id == candidate.StartParagraphId));
    }

    [Fact]
    public void Edge_only_heading_fragments_are_not_presented_as_reliable_chapters()
    {
        var titles = new Dictionary<int, string> { [1] = "PUBLISHER EDITION", [10] = "OTHER AVAILABLE VOLUMES" };
        var fixture = Pages(10, page => ($"{page} A COLLECTION OF ESSAYS", $"Footer {page}"), chapterTitles: titles);
        var margins = RunningMarginDetector.Detect(fixture.Paragraphs);

        var candidates = new ChapterCandidateDetector().Detect(fixture.Paragraphs, [], margins);

        Assert.NotEmpty(candidates);
        Assert.DoesNotContain(candidates, candidate => candidate.Recommended && candidate.SuggestedKind == ReadingSectionKind.Chapter);
    }

    [Fact]
    public void First_unnumbered_opening_survives_when_later_pages_echo_it_as_a_running_header()
    {
        var bookId = Guid.NewGuid();
        var paragraphs = new List<Paragraph>();
        var order = 0;
        for (var page = 1; page <= 8; page++)
        {
            var title = page <= 4 ? "FIRST LIGHT" : "DEEP WATER";
            paragraphs.Add(new Paragraph
            {
                Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = order++, PageNumber = page,
                PageParagraphIndex = 0, Text = title
            });
            paragraphs.Add(new Paragraph
            {
                Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = order++, PageNumber = page,
                PageParagraphIndex = 1, Text = $"This substantive passage on page {page} continues the essay in complete sentences."
            });
        }

        var margins = RunningMarginDetector.Detect(paragraphs);
        var candidates = new ChapterCandidateDetector().Detect(paragraphs, [], margins);

        Assert.Contains(candidates, candidate => candidate.Title == "FIRST LIGHT" && candidate.Recommended);
        Assert.Contains(candidates, candidate => candidate.Title == "DEEP WATER" && candidate.Recommended);
    }

    private static PageFixture Pages(
        int count,
        Func<int, (string Header, string Footer)> text,
        int? chapterPage = null,
        IReadOnlyDictionary<int, string>? chapterTitles = null)
    {
        var subjects = new[] { "orchards", "printing", "navigation", "commerce", "letters", "libraries", "weather", "craftsmanship" };
        var bookId = Guid.NewGuid();
        var paragraphs = new List<Paragraph>();
        var headers = new List<Paragraph>();
        var body = new List<Paragraph>();
        var footers = new List<Paragraph>();
        var order = 0;
        for (var page = 1; page <= count; page++)
        {
            var values = text(page);
            headers.Add(Add(values.Header, page, 0));
            var chapterTitle = chapterPage == page
                ? "CHAPTER 2 A GENUINE OPENING"
                : chapterTitles?.GetValueOrDefault(page);
            if (chapterTitle is not null) body.Add(Add(chapterTitle, page, 1));
            body.Add(Add($"This substantive passage discusses {subjects[(page - 1) % subjects.Length]} and remains available to the reader.", page, chapterTitle is not null ? 2 : 1));
            footers.Add(Add(values.Footer, page, chapterTitle is not null ? 3 : 2));
        }
        return new PageFixture(paragraphs, headers, body, footers);

        Paragraph Add(string value, int page, int index)
        {
            var paragraph = new Paragraph
            {
                Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = order++, PageNumber = page,
                PageParagraphIndex = index, Text = value
            };
            paragraphs.Add(paragraph);
            return paragraph;
        }
    }

    private sealed record PageFixture(
        IReadOnlyList<Paragraph> Paragraphs,
        IReadOnlyList<Paragraph> Headers,
        IReadOnlyList<Paragraph> Body,
        IReadOnlyList<Paragraph> Footers);
}

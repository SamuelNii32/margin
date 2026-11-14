using Margin.Api.Books;
using Margin.Api.Domain;

namespace Margin.Api.Tests;

public sealed class ChapterCandidateTests
{
    [Fact]
    public void Synthetic_numbered_book_distinguishes_part_and_chapters()
    {
        var paragraphs = Paragraphs(
            (1, "Copyright"), (3, "PART I FOUNDATIONS"), (4, "CHAPTER 1 BEGINNINGS"),
            (5, "Chapter text."), (12, "CHAPTER 2 CONSEQUENCES"), (13, "More chapter text."));
        var bookmarks = new[]
        {
            new BookmarkStructure("Copyright", 1, 0, false, null),
            new BookmarkStructure("Part I Foundations", 3, 0, true, null),
            new BookmarkStructure("Chapter 1 Beginnings", 4, 1, false, "Part I Foundations"),
            new BookmarkStructure("Chapter 2 Consequences", 12, 1, false, "Part I Foundations")
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.Equal(ReadingSectionKind.FrontMatter, candidates[0].SuggestedKind);
        Assert.Equal(ReadingSectionKind.Part, candidates[1].SuggestedKind);
        Assert.All(candidates.Skip(2), item => Assert.Equal(ReadingSectionKind.Chapter, item.SuggestedKind));
        Assert.Equal(1, candidates[2].HierarchyLevel);
    }

    [Fact]
    public void Synthetic_unnumbered_peer_bookmarks_are_editable_chapter_suggestions()
    {
        var paragraphs = Paragraphs((2, "Beginnings"), (8, "Choosing Carefully"), (16, "A Different Future"));
        var bookmarks = new[]
        {
            new BookmarkStructure("Beginnings", 2, 0, false, null),
            new BookmarkStructure("Choosing Carefully", 8, 0, false, null),
            new BookmarkStructure("A Different Future", 16, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.Equal(3, candidates.Count);
        Assert.All(candidates, item =>
        {
            Assert.Equal(ReadingSectionKind.Chapter, item.SuggestedKind);
            Assert.Equal(CandidateConfidence.Medium, item.Confidence);
            Assert.True(item.Recommended);
        });
    }

    [Fact]
    public void Synthetic_nested_bookmarks_preserve_actual_chapters_and_parent_hierarchy()
    {
        var paragraphs = Paragraphs((3, "Ways of Seeing"), (4, "Attention"), (15, "Memory"));
        var bookmarks = new[]
        {
            new BookmarkStructure("Ways of Seeing", 3, 0, true, null),
            new BookmarkStructure("Attention", 4, 1, false, "Ways of Seeing"),
            new BookmarkStructure("Memory", 15, 1, false, "Ways of Seeing")
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.Equal(ReadingSectionKind.Part, candidates[0].SuggestedKind);
        Assert.Equal(new[] { "Attention", "Memory" }, candidates.Skip(1).Select(x => x.Title));
        Assert.All(candidates.Skip(1), item =>
        {
            Assert.Equal(1, item.HierarchyLevel);
            Assert.Equal("Ways of Seeing", item.ParentTitle);
            Assert.Equal(ReadingSectionKind.Chapter, item.SuggestedKind);
        });
    }

    [Fact]
    public void Synthetic_no_bookmarks_fixture_uses_headings_and_keeps_multiple_boundaries_on_one_page()
    {
        var paragraphs = Paragraphs((1, "PREFACE"), (3, "FIRST STEPS"), (9, "MAKING CHOICES"), (9, "LOOKING AHEAD"), (20, "APPENDIX"));

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, []);

        Assert.Contains(candidates, x => x.Title == "PREFACE" && x.SuggestedKind == ReadingSectionKind.FrontMatter);
        Assert.Equal(2, candidates.Count(x => x.StartPage == 9));
        Assert.Contains(candidates, x => x.Title == "APPENDIX" && x.SuggestedKind == ReadingSectionKind.BackMatter);
        Assert.Equal(candidates.Count, candidates.Select(x => x.StartParagraphId).Distinct().Count());
    }

    [Fact]
    public void Synthetic_front_and_back_matter_keep_exact_source_paragraphs_and_pages()
    {
        var paragraphs = Paragraphs((1, "Epigraph"), (2, "Introduction"), (22, "Afterword"), (22, "Notes"));
        var bookmarks = new[]
        {
            new BookmarkStructure("Epigraph", 1, 0, false, null),
            new BookmarkStructure("Introduction", 2, 0, false, null),
            new BookmarkStructure("Afterword", 22, 0, false, null),
            new BookmarkStructure("Notes", 22, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.Equal(paragraphs.Select(x => x.Id), candidates.Select(x => x.StartParagraphId));
        Assert.Equal(new[] { 1, 2, 22, 22 }, candidates.Select(x => x.StartPage));
        Assert.Equal(CandidateConfidence.Medium, candidates[1].Confidence);
        Assert.All(candidates.Skip(2), item => Assert.Equal(ReadingSectionKind.BackMatter, item.SuggestedKind));
    }

    [Fact]
    public void Synthetic_sources_merge_at_the_extracted_boundary_without_contents_duplicates()
    {
        var paragraphs = Paragraphs(
            (1, "CONTENTS"), (1, "Chapter 1 Starting Out ........ 4"), (2, "Chapter 2 Looking Further ........ 12"),
            (4, "CHAPTER 1 STARTING OUT"), (5, "The first chapter begins here."),
            (12, "CHAPTER 2 LOOKING FURTHER"), (13, "The next chapter begins here."));
        var bookmarks = new[]
        {
            new BookmarkStructure("Chapter 1 Starting Out", 4, 0, false, null),
            new BookmarkStructure("Chapter 2 Looking Further", 12, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.Single(candidates, x => x.StartParagraphId == paragraphs[3].Id);
        Assert.Single(candidates, x => x.StartParagraphId == paragraphs[5].Id);
        Assert.DoesNotContain(candidates, x => x.StartParagraphId == paragraphs[1].Id || x.StartParagraphId == paragraphs[2].Id);
        Assert.Equal(candidates.Count, candidates.Select(x => x.StartParagraphId).Distinct().Count());
    }

    [Fact]
    public void Synthetic_substantive_introduction_missing_from_bookmarks_is_discovered()
    {
        var paragraphs = Paragraphs(
            (1, "EPIGRAPH"), (1, "A short quotation."),
            (3, "INTRODUCTION"), (3, "This introduction establishes the central argument."),
            (6, "CHAPTER 1 BEGINNINGS"), (7, "Chapter text."),
            (14, "CHAPTER 2 CONSEQUENCES"), (15, "More chapter text."));
        var bookmarks = new[]
        {
            new BookmarkStructure("Epigraph", 1, 0, false, null),
            new BookmarkStructure("Chapter 1 Beginnings", 6, 0, false, null),
            new BookmarkStructure("Chapter 2 Consequences", 14, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);
        var epigraph = Assert.Single(candidates, x => x.Title.Equals("EPIGRAPH", StringComparison.OrdinalIgnoreCase));
        var introduction = Assert.Single(candidates, x => x.Title.Equals("INTRODUCTION", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(ReadingSectionKind.FrontMatter, introduction.SuggestedKind);
        Assert.Equal(paragraphs[2].Id, introduction.StartParagraphId);
        Assert.Equal(1, epigraph.EndPage);
        Assert.Equal(3, introduction.StartPage);
        Assert.Equal(3, introduction.EndPage);
    }

    [Fact]
    public void Synthetic_neighbour_evidence_separates_empty_divider_from_short_substantive_chapter()
    {
        var paragraphs = Paragraphs(
            (5, "CHAPTER 1 OPENING"), (6, "Opening text."),
            (10, "PRACTICAL METHODS"), (11, "CHAPTER 2 NEXT STEPS"), (12, "Second chapter text."),
            (20, "A Brief Reflection"), (20, "This short chapter makes one substantive point."),
            (21, "CHAPTER 3 MOVING ON"), (22, "Third chapter text."));
        var bookmarks = new[]
        {
            new BookmarkStructure("Chapter 1 Opening", 5, 0, false, null),
            new BookmarkStructure("Practical Methods", 10, 0, false, null),
            new BookmarkStructure("Chapter 2 Next Steps", 11, 0, false, null),
            new BookmarkStructure("A Brief Reflection", 20, 0, false, null),
            new BookmarkStructure("Chapter 3 Moving On", 21, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);
        var divider = Assert.Single(candidates, x => x.Title.Equals("Practical Methods", StringComparison.OrdinalIgnoreCase));
        var shortChapter = Assert.Single(candidates, x => x.Title.Equals("A Brief Reflection", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(ReadingSectionKind.Part, divider.SuggestedKind);
        Assert.Equal(ReadingSectionKind.Chapter, shortChapter.SuggestedKind);
        Assert.False(shortChapter.Recommended);
    }

    [Fact]
    public void Synthetic_appendix_descendants_remain_back_matter_even_when_nested()
    {
        var paragraphs = Paragraphs((20, "APPENDIX A"), (21, "Reference Tables"), (22, "Detailed Notes"));
        var bookmarks = new[]
        {
            new BookmarkStructure("Appendix A", 20, 0, true, null),
            new BookmarkStructure("Reference Tables", 21, 1, true, "Appendix A"),
            new BookmarkStructure("Detailed Notes", 22, 2, false, "Reference Tables")
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.All(candidates, candidate => Assert.Equal(ReadingSectionKind.BackMatter, candidate.SuggestedKind));
    }

    [Fact]
    public void Supplementary_heading_discovery_never_displaces_late_reliable_bookmarks()
    {
        var source = new List<(int Page, string Text)>();
        for (var index = 1; index <= 130; index++)
        {
            source.Add((index, $"Internal Topic {index}"));
            source.Add((index, "This paragraph discusses a local topic within the surrounding chapter and is not a new chapter."));
        }
        for (var chapter = 1; chapter <= 20; chapter++)
        {
            source.Add((200 + chapter, $"CHAPTER {chapter} EXAMPLE TITLE"));
            source.Add((200 + chapter, "This is substantive chapter text used by the synthetic detector fixture."));
        }
        var paragraphs = Paragraphs(source.ToArray());
        var bookmarks = Enumerable.Range(1, 20)
            .Select(chapter => new BookmarkStructure($"Chapter {chapter} Example Title", 200 + chapter, 0, false, null))
            .ToArray();

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);
        var numbered = candidates.Where(x => x.Source == "PDF bookmark" && x.Title.StartsWith("Chapter ", StringComparison.OrdinalIgnoreCase)).ToList();

        Assert.Equal(20, numbered.Count);
        Assert.Equal("Chapter 20 Example Title", numbered[^1].Title);
        Assert.DoesNotContain(candidates, x => x.Title.StartsWith("Internal Topic", StringComparison.Ordinal));
        Assert.NotEqual(100, candidates.Count);
    }

    [Fact]
    public void Split_contents_mentions_do_not_compete_with_actual_bookmark_boundaries()
    {
        var paragraphs = Paragraphs(
            (1, "CONTENTS"), (1, "CHAPTER 1"), (1, "Starting Here"), (2, "CHAPTER 2"), (2, "Moving Forward"),
            (5, "CHAPTER 1 STARTING HERE"), (5, "This first chapter contains substantive prose after its actual heading."),
            (12, "CHAPTER 2 MOVING FORWARD"), (12, "This second chapter contains substantive prose after its actual heading."));
        var bookmarks = new[]
        {
            new BookmarkStructure("Chapter 1 Starting Here", 5, 0, false, null),
            new BookmarkStructure("Chapter 2 Moving Forward", 12, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.Equal(2, candidates.Count);
        Assert.Equal(new[] { paragraphs[5].Id, paragraphs[7].Id }, candidates.Select(x => x.StartParagraphId));
        Assert.All(candidates, x => Assert.Equal("PDF bookmark", x.Source));
    }

    [Fact]
    public void Strong_missing_chapter_heading_fills_a_bookmark_gap_without_adding_internal_headings()
    {
        var paragraphs = Paragraphs(
            (3, "CHAPTER 1 OPENING"), (4, "The opening chapter has enough substantive prose to establish its subject clearly."),
            (8, "A Local Observation"), (8, "This is an internal discussion heading and remains inside the current chapter."),
            (20, "CHAPTER 2 MIDDLE"), (21, "The middle chapter has enough substantive prose to establish its subject clearly."),
            (32, "CHAPTER 3 ENDING"), (33, "The ending chapter has enough substantive prose to establish its subject clearly."));
        var bookmarks = new[]
        {
            new BookmarkStructure("Chapter 1 Opening", 3, 0, false, null),
            new BookmarkStructure("Chapter 3 Ending", 32, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.Contains(candidates, x => x.Title == "CHAPTER 2 MIDDLE" && x.Source == "Detected heading");
        Assert.DoesNotContain(candidates, x => x.Title == "A Local Observation");
        Assert.Equal(3, candidates.Count(x => x.SuggestedKind == ReadingSectionKind.Chapter));
    }

    [Fact]
    public void Text_chapter_labels_inside_notes_remain_back_matter()
    {
        var paragraphs = Paragraphs(
            (3, "CHAPTER 1 OPENING"), (4, "The opening chapter contains substantive text for this fixture."),
            (12, "CHAPTER 2 CONTINUING"), (13, "The second chapter contains substantive text for this fixture."),
            (30, "NOTES"), (31, "CHAPTER 1"), (31, "A reference note for material in the opening chapter."),
            (32, "CHAPTER 2"), (32, "A reference note for material in the second chapter."));
        var bookmarks = new[]
        {
            new BookmarkStructure("Chapter 1 Opening", 3, 0, false, null),
            new BookmarkStructure("Chapter 2 Continuing", 12, 0, false, null),
            new BookmarkStructure("Notes", 30, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);
        var noteLabels = candidates.Where(x => x.StartPage is 31 or 32).ToList();

        Assert.Equal(2, noteLabels.Count);
        Assert.All(noteLabels, candidate =>
        {
            Assert.Equal(ReadingSectionKind.BackMatter, candidate.SuggestedKind);
            Assert.True(candidate.Recommended);
        });
        Assert.Equal(2, candidates.Count(x => x.Recommended && x.SuggestedKind == ReadingSectionKind.Chapter));
    }

    [Fact]
    public void Number_at_start_of_prose_is_not_a_numbered_chapter_heading()
    {
        var paragraphs = Paragraphs(
            (3, "1 A Genuine Beginning"), (4, "The first chapter contains substantive text for this fixture."),
            (8, "100 percent of participants improved, according to the detailed reference note."),
            (14, "2 A Genuine Continuation"), (15, "The second chapter contains substantive text for this fixture."));
        var bookmarks = new[]
        {
            new BookmarkStructure("1 A Genuine Beginning", 3, 0, false, null),
            new BookmarkStructure("2 A Genuine Continuation", 14, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);

        Assert.DoesNotContain(candidates, candidate => candidate.StartParagraphId == paragraphs[2].Id);
        Assert.Equal(new[] { paragraphs[0].Id, paragraphs[3].Id },
            candidates.Where(x => x.Recommended && x.SuggestedKind == ReadingSectionKind.Chapter).Select(x => x.StartParagraphId));
    }

    [Fact]
    public void Combined_contents_block_does_not_duplicate_the_actual_introduction()
    {
        var paragraphs = Paragraphs(
            (1, "Contents Title Page Copyright"), (1, "Introduction: An Opening Story"),
            (2, "Part One Foundations 1 A Beginning 2 A Continuation"),
            (4, "INTRODUCTION"), (4, "This introduction establishes the argument with substantive prose."),
            (10, "CHAPTER 1 A BEGINNING"), (11, "The first chapter contains substantive text for this fixture."),
            (20, "CHAPTER 2 A CONTINUATION"), (21, "The second chapter contains substantive text for this fixture."));
        var bookmarks = new[]
        {
            new BookmarkStructure("Chapter 1 A Beginning", 10, 0, false, null),
            new BookmarkStructure("Chapter 2 A Continuation", 20, 0, false, null)
        };

        var candidates = new ChapterCandidateDetector().Detect(paragraphs, bookmarks);
        var introductions = candidates.Where(x => x.Title.StartsWith("Introduction", StringComparison.OrdinalIgnoreCase)).ToList();

        var introduction = Assert.Single(introductions);
        Assert.Equal(paragraphs[3].Id, introduction.StartParagraphId);
        Assert.Equal(ReadingSectionKind.FrontMatter, introduction.SuggestedKind);
    }

    private static IReadOnlyList<Paragraph> Paragraphs(params (int Page, string Text)[] source)
    {
        var bookId = Guid.NewGuid();
        return source.Select((item, order) => new Paragraph
        {
            Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = order, PageNumber = item.Page,
            PageParagraphIndex = source.Take(order).Count(x => x.Page == item.Page), Text = item.Text
        }).ToList();
    }
}

using System.Text.RegularExpressions;
using Margin.Api.Domain;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Outline;

namespace Margin.Api.Books;

public sealed record BookmarkStructure(string Title, int PageNumber, int Level, bool HasChildren, string? ParentTitle);

public sealed partial class ChapterCandidateDetector
{
    public IReadOnlyList<ChapterCandidateDto> Detect(Stream pdf, IReadOnlyList<Paragraph> paragraphs)
    {
        if (paragraphs.Count == 0) return [];
        using var document = PdfDocument.Open(pdf);
        var bookmarks = new List<BookmarkStructure>();
        if (document.TryGetBookmarks(out var outline))
            Flatten(outline.Roots, 0, null, bookmarks);
        return Detect(paragraphs, bookmarks, RunningMarginDetector.Detect(paragraphs),
            FindVisualHeadings(document, paragraphs));
    }

    // Public to make the structure classifier testable with clearly synthetic book fixtures.
    public IReadOnlyList<ChapterCandidateDto> Detect(IReadOnlyList<Paragraph> paragraphs, IReadOnlyList<BookmarkStructure> bookmarks)
        => Detect(paragraphs, bookmarks, new HashSet<Guid>(), []);

    public IReadOnlyList<ChapterCandidateDto> Detect(
        IReadOnlyList<Paragraph> paragraphs,
        IReadOnlyList<BookmarkStructure> bookmarks,
        IReadOnlySet<Guid> runningMarginParagraphIds)
        => Detect(paragraphs, bookmarks, runningMarginParagraphIds, []);

    private IReadOnlyList<ChapterCandidateDto> Detect(
        IReadOnlyList<Paragraph> paragraphs,
        IReadOnlyList<BookmarkStructure> bookmarks,
        IReadOnlySet<Guid> runningMarginParagraphIds,
        IReadOnlyList<VisualHeading> visualHeadings)
    {
        if (paragraphs.Count == 0) return [];
        var candidates = new Dictionary<Guid, RawCandidate>();
        var validBookmarks = bookmarks.Where(x => x.PageNumber >= 1 && !string.IsNullOrWhiteSpace(x.Title)).ToList();
        var frontMatterBranches = ExpandBookmarkBranches(validBookmarks,
            title => FrontMatterHeading().IsMatch(title) || AmbiguousOpeningHeading().IsMatch(title));
        var backMatterBranches = ExpandBookmarkBranches(validBookmarks, title => BackMatterHeading().IsMatch(title));
        var embeddedNumberedHeadings = FindEmbeddedNumberedHeadings(paragraphs, runningMarginParagraphIds);
        var hasTextChapterSequence = paragraphs.Count(x => !runningMarginParagraphIds.Contains(x.Id)
                && IsStructuredChapterHeading(CleanTitle(x.Text), x)) >= 2
            || embeddedNumberedHeadings.Count >= 2;
        var hasExplicitChapterSequence = validBookmarks.Count(x => IsChapterHeading(CleanTitle(x.Title))) >= 2
            || hasTextChapterSequence;
        var contents = FindContentsEvidence(paragraphs);

        if (validBookmarks.Count > 0)
        {
            var peerCounts = validBookmarks.GroupBy(x => x.Level).ToDictionary(x => x.Key, x => x.Count());
            foreach (var bookmark in validBookmarks)
            {
                var paragraph = FindBookmarkParagraph(paragraphs, bookmark.Title, bookmark.PageNumber, contents);
                if (paragraph is null) continue;
                var parentKey = bookmark.ParentTitle is null ? null : Normalize(bookmark.ParentTitle);
                var classification = Classify(bookmark.Title, paragraph.ReadingOrder, paragraphs.Count, bookmark.HasChildren,
                    peerCounts.GetValueOrDefault(bookmark.Level), true, bookmark.ParentTitle, hasExplicitChapterSequence,
                    parentKey is not null && frontMatterBranches.Contains(parentKey),
                    parentKey is not null && backMatterBranches.Contains(parentKey));
                Add(candidates, new RawCandidate(CleanTitle(bookmark.Title), paragraph, "PDF bookmark", bookmark.Level,
                    bookmark.ParentTitle, classification.Kind, classification.Confidence, classification.Reason,
                    classification.Recommended, Priority(classification.Confidence, true), IsChapterHeading(CleanTitle(bookmark.Title))));
            }
        }

        // Bookmarks are often incomplete. Supplement their mapped boundaries conservatively: source headings
        // fill structural gaps, while contents entries provide corroborating titles rather than peer candidates.
        var bookmarkCandidates = candidates.Values.Where(x => x.Source == "PDF bookmark").ToList();
        AddEmbeddedNumberedCandidates(candidates, embeddedNumberedHeadings);
        AddVisualHeadingCandidates(candidates, visualHeadings, paragraphs, hasExplicitChapterSequence,
            hasTextChapterSequence && bookmarkCandidates.Count == 0 && contents is null, contents);
        AddHeadingCandidates(paragraphs, candidates, bookmarkCandidates, contents, hasExplicitChapterSequence, runningMarginParagraphIds);
        AddContentsMatches(paragraphs, candidates, bookmarkCandidates, contents, hasExplicitChapterSequence, runningMarginParagraphIds);

        var ordered = candidates.Values
            .Where(x => x.Paragraph.ReadingOrder >= paragraphs[0].ReadingOrder)
            .OrderBy(x => x.Paragraph.ReadingOrder)
            .ThenByDescending(x => x.Priority)
            .GroupBy(x => x.Paragraph.Id)
            .Select(x => x.OrderByDescending(candidate => candidate.Priority).First())
            .ToList();
        ordered = RefineWithNeighbours(ordered, paragraphs, hasExplicitChapterSequence);

        return ordered.Select((candidate, index) =>
        {
            var endOrder = index + 1 < ordered.Count ? ordered[index + 1].Paragraph.ReadingOrder - 1 : paragraphs[^1].ReadingOrder;
            var ending = paragraphs.Last(x => x.ReadingOrder <= endOrder);
            return new ChapterCandidateDto(candidate.Title, candidate.Paragraph.Id, candidate.Paragraph.ReadingOrder,
                candidate.Paragraph.PageNumber, ending.PageNumber, candidate.Source, candidate.Kind, candidate.Level,
                candidate.ParentTitle, candidate.Confidence, candidate.Reason, candidate.Recommended,
                Preview(candidate.Paragraph.Text), Preview(ending.Text));
        }).ToList();
    }

    private static IReadOnlyList<VisualHeading> FindVisualHeadings(
        PdfDocument document,
        IReadOnlyList<Paragraph> paragraphs)
    {
        var lines = new List<VisualLine>();
        for (var pageNumber = 1; pageNumber <= document.NumberOfPages; pageNumber++)
        {
            var letters = document.GetPage(pageNumber).Letters.Where(x => !string.IsNullOrEmpty(x.Value)).ToList();
            var pageLines = new List<List<Letter>>();
            foreach (var letter in letters.OrderByDescending(x => x.StartBaseLine.Y).ThenBy(x => x.StartBaseLine.X))
            {
                var tolerance = Math.Max(2, letter.PointSize * .35);
                var line = pageLines.FirstOrDefault(candidate =>
                    Math.Abs(candidate.Average(x => x.StartBaseLine.Y) - letter.StartBaseLine.Y) <= tolerance);
                if (line is null) pageLines.Add([letter]); else line.Add(letter);
            }

            foreach (var line in pageLines)
            {
                var text = VisualLineText(line);
                if (!string.IsNullOrWhiteSpace(text))
                    lines.Add(new VisualLine(pageNumber, CleanTitle(text), line.Average(x => x.PointSize),
                        line.Average(x => x.StartBaseLine.Y)));
            }
        }

        var bodySizes = lines.Where(x => x.Title.Count(char.IsLetter) >= 25).Select(x => x.PointSize).Order().ToList();
        if (bodySizes.Count == 0) return [];
        var bodySize = bodySizes[bodySizes.Count / 2];
        var prominent = lines.Where(x => x.Title.Length is >= 3 and <= 120
                && x.Title.Count(char.IsLetter) >= 4
                && x.PointSize >= bodySize + 1.5
                && x.PointSize >= bodySize * 1.12
                && !PageNumberAtMargin().IsMatch(x.Title))
            .ToList();
        var explicitSizes = prominent.Where(x => NamedChapterHeading().IsMatch(x.Title)
                || BareNumberedHeading().IsMatch(x.Title)
                || VisualNumberedLabelHeading().IsMatch(x.Title))
            .Select(x => x.PointSize).Order().ToList();
        var structuralSize = explicitSizes.Count == 0 ? bodySize + 1.5 : explicitSizes[explicitSizes.Count / 2];
        var repeatedTitles = prominent.GroupBy(x => Normalize(x.Title), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);

        var mapped = new List<VisualHeading>();
        foreach (var line in prominent.Where(x => !repeatedTitles.Contains(Normalize(x.Title))))
        {
            var normalized = Normalize(line.Title);
            var paragraph = paragraphs.FirstOrDefault(x => x.PageNumber == line.PageNumber
                && Normalize(x.Text).Contains(normalized, StringComparison.Ordinal));
            if (paragraph is null) continue;
            mapped.Add(new VisualHeading(line.Title, line.PointSize, line.Y, paragraph,
                line.PointSize >= structuralSize - .5));
        }

        // If adjacent display lines were reconstructed into one paragraph, the line nearest the
        // substantive prose is the usable boundary; earlier lines are usually part labels/subtitles.
        return mapped.GroupBy(x => x.Paragraph.Id)
            .Select(group => group.OrderBy(x => x.Y).First())
            .ToList();
    }

    private static string VisualLineText(IReadOnlyList<Letter> line)
    {
        var builder = new System.Text.StringBuilder();
        Letter? previous = null;
        foreach (var letter in line.OrderBy(x => x.StartBaseLine.X))
        {
            if (previous is not null && !char.IsWhiteSpace(previous.Value[^1]) && !char.IsWhiteSpace(letter.Value[0]))
            {
                var gap = letter.StartBaseLine.X - previous.EndBaseLine.X;
                if (gap > Math.Max(1, previous.Width * .45)) builder.Append(' ');
            }
            builder.Append(letter.Value);
            previous = letter;
        }
        return builder.ToString();
    }

    private static void AddVisualHeadingCandidates(
        IDictionary<Guid, RawCandidate> candidates,
        IReadOnlyList<VisualHeading> headings,
        IReadOnlyList<Paragraph> paragraphs,
        bool hasExplicitChapterSequence,
        bool canTrustGenericChapterTypography,
        ContentsEvidence? contents)
    {
        var firstPage = paragraphs.Min(x => x.PageNumber);
        var openingVisuals = headings.Where(x => x.Paragraph.PageNumber == firstPage).ToList();
        var openingDisplay = openingVisuals.Count >= 2
            && !paragraphs.Any(x => x.PageNumber == firstPage && LooksLikeSubstantiveProse(x));
        foreach (var heading in headings)
        {
            if (contents is not null && heading.Paragraph.ReadingOrder >= contents.Heading.ReadingOrder
                && heading.Paragraph.ReadingOrder <= contents.EndReadingOrder) continue;
            var classification = Classify(heading.Title, heading.Paragraph.ReadingOrder, paragraphs.Count,
                false, headings.Count, false, null, hasExplicitChapterSequence, false, false);
            if (openingDisplay && heading.Paragraph.PageNumber == firstPage)
                classification = new(ReadingSectionKind.FrontMatter, CandidateConfidence.High,
                    "This visually prominent line is part of the opening title display.", true);
            else if (classification.Kind == ReadingSectionKind.Chapter && contents is not null
                && contents.Entries.Any(entry => ComparableTitle(Normalize(entry))
                    .Equals(ComparableTitle(Normalize(heading.Title)), StringComparison.Ordinal)))
                classification = heading.Paragraph.PageNumber <= Math.Max(2, (int)Math.Floor(paragraphs[^1].PageNumber * .1))
                    ? new(ReadingSectionKind.FrontMatter, CandidateConfidence.Medium,
                        "This visually prominent heading is listed in the opening contents and occurs before the main body.", true)
                    : new(ReadingSectionKind.Chapter, CandidateConfidence.Medium,
                        "This visually prominent source heading is explicitly listed in the document's contents.", true);
            else if (classification.Kind == ReadingSectionKind.Chapter && !IsChapterHeading(heading.Title))
                classification = canTrustGenericChapterTypography && heading.MatchesChapterScale
                    ? new(ReadingSectionKind.Chapter, CandidateConfidence.Medium,
                        "A visually prominent standalone heading matches the document's chapter typography.", true)
                    : new(ReadingSectionKind.Chapter, CandidateConfidence.Low,
                        "This visually prominent heading may be an internal subsection; verify before including it.", false);
            Add(candidates, new RawCandidate(heading.Title, heading.Paragraph, "PDF typography", 0, null,
                classification.Kind, classification.Confidence, classification.Reason, classification.Recommended,
                Priority(classification.Confidence, false) + 2, IsChapterHeading(heading.Title)));
        }
    }

    private static IReadOnlyList<EmbeddedHeading> FindEmbeddedNumberedHeadings(
        IReadOnlyList<Paragraph> paragraphs,
        IReadOnlySet<Guid> runningMarginParagraphIds)
    {
        var found = new List<EmbeddedHeading>();
        foreach (var paragraph in paragraphs.Where(x => !runningMarginParagraphIds.Contains(x.Id)))
        {
            var match = EmbeddedNumberedLabelHeading().Match(paragraph.Text);
            if (!match.Success || !int.TryParse(match.Groups["number"].Value, out var number)) continue;
            found.Add(new EmbeddedHeading(
                CleanTitle($"{match.Groups["label"].Value} {number}: {match.Groups["title"].Value}"),
                match.Groups["label"].Value, number, paragraph));
        }

        // Require a repeated label and a contiguous sequence. A lone "Lesson N:"-shaped
        // reference in prose is not enough structural evidence.
        var sequence = found.GroupBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.GroupBy(x => x.Number)
                .Select(numberGroup => numberGroup.OrderBy(x => x.Paragraph.ReadingOrder).First())
                .OrderBy(x => x.Number).ToList())
            .Where(group => group.Count >= 2
                && !group.Zip(group.Skip(1), (left, right) => right.Number - left.Number).Any(gap => gap > 1))
            .OrderByDescending(group => group.Count)
            .FirstOrDefault();
        if (sequence is null) return [];
        return sequence.GroupBy(x => x.Number)
            .Select(group => group.OrderBy(x => x.Paragraph.ReadingOrder).First())
            .OrderBy(x => x.Paragraph.ReadingOrder)
            .ToList();
    }

    private static void AddEmbeddedNumberedCandidates(
        IDictionary<Guid, RawCandidate> candidates,
        IReadOnlyList<EmbeddedHeading> headings)
    {
        foreach (var heading in headings)
        {
            Add(candidates, new RawCandidate(heading.Title, heading.Paragraph, "Detected numbered heading", 0, null,
                ReadingSectionKind.Chapter, CandidateConfidence.High,
                "The extracted text contains an explicit numbered-label heading in a consistent sequence.", true,
                Priority(CandidateConfidence.High, false), true));
        }
    }

    private static void Flatten(IReadOnlyList<BookmarkNode> nodes, int level, string? parentTitle, ICollection<BookmarkStructure> result)
    {
        foreach (var node in nodes)
        {
            if (node is DocumentBookmarkNode documentNode)
                result.Add(new BookmarkStructure(documentNode.Title, documentNode.PageNumber, level, documentNode.Children.Count > 0, parentTitle));
            Flatten(node.Children, level + 1, node.Title, result);
        }
    }

    private static void AddHeadingCandidates(
        IReadOnlyList<Paragraph> paragraphs,
        IDictionary<Guid, RawCandidate> candidates,
        IReadOnlyList<RawCandidate> bookmarkCandidates,
        ContentsEvidence? contents,
        bool hasExplicitChapterSequence,
        IReadOnlySet<Guid> runningMarginParagraphIds)
    {
        var possible = paragraphs.Where(x => x.Text.Length is >= 3 and <= 140)
            .Where(x => !runningMarginParagraphIds.Contains(x.Id)
                || IsProtectedStructuralHeading(CleanTitle(x.Text))
                || IsPossibleFirstOpening(x, paragraphs))
            .Where(x => IsStrongHeading(CleanTitle(x.Text), x) || LooksLikeStandaloneHeading(CleanTitle(x.Text), x))
            .ToList();
        var standalone = possible.Where(x => !IsStrongHeading(CleanTitle(x.Text), x)).ToList();
        var standaloneCount = HasDistributedStandaloneStructure(standalone, paragraphs) ? standalone.Count : 0;
        var repeatedGenericRanges = standalone
            .GroupBy(x => Normalize(CleanTitle(x.Text)), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Select(x => x.PageNumber).Order().ToList())
            .Where(pages => pages[^1] - pages[0] <= 6)
            .Select(pages => (First: pages[0], Last: pages[^1]))
            .ToList();
        var firstPageNumber = paragraphs.Min(x => x.PageNumber);
        var firstPageGenericHeadings = standalone.Where(x => x.PageNumber == firstPageNumber).ToList();
        var firstPageIsDisplayMatter = firstPageGenericHeadings.Count >= 2
            && !paragraphs.Any(x => x.PageNumber == firstPageNumber && LooksLikeSubstantiveProse(x));
        var chapterAnchors = bookmarkCandidates
            .Where(x => x.Kind == ReadingSectionKind.Chapter && x.Recommended)
            .OrderBy(x => x.Paragraph.ReadingOrder)
            .ToList();
        foreach (var paragraph in possible)
        {
            var title = CleanTitle(paragraph.Text);
            var strongHeading = IsStrongHeading(title, paragraph);
            var enclosingBackMatter = IsInsideBackMatter(paragraph, bookmarkCandidates);
            var openingDisplayMatter = !strongHeading && firstPageIsDisplayMatter && paragraph.PageNumber == firstPageNumber;
            if (IsContentsMention(paragraph, title, paragraphs, contents)) continue;
            if (OverlapsBookmarkBoundary(paragraph, title, bookmarkCandidates)) continue;
            // Diagram keys and recurring callouts can look exactly like short all-caps headings. If a
            // generic label repeats, suppress the whole nearby label cluster rather than promoting each
            // word to a learning chapter.
            if (!strongHeading
                && title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 2
                && repeatedGenericRanges.Any(range =>
                    paragraph.PageNumber >= range.First && paragraph.PageNumber <= range.Last)) continue;
            if (!strongHeading && !ShouldFillStructuralGap(paragraph, paragraphs, chapterAnchors)) continue;
            if (!enclosingBackMatter && BareNumberedHeading().IsMatch(title) && !NamedChapterHeading().IsMatch(title)
                && !ShouldFillStructuralGap(paragraph, paragraphs, chapterAnchors)) continue;

            var structuralPeers = strongHeading ? 0 : standaloneCount;
            var classification = Classify(title, paragraph.ReadingOrder, paragraphs.Count, false, structuralPeers, false, null,
                hasExplicitChapterSequence, openingDisplayMatter, enclosingBackMatter);
            if (openingDisplayMatter)
                classification = new(ReadingSectionKind.FrontMatter, CandidateConfidence.High,
                    "This heading is on the opening title display, so it remains front matter rather than a learning chapter.", true);
            else if (contents is not null
                && classification.Kind == ReadingSectionKind.Chapter
                && !IsChapterHeading(title)
                && !contents.Entries.Any(entry => ComparableTitle(Normalize(entry))
                    .Equals(ComparableTitle(Normalize(title)), StringComparison.Ordinal)))
                classification = new(ReadingSectionKind.Chapter, CandidateConfidence.Low,
                    "A readable contents map exists, but it does not corroborate this heading-shaped line.", false);
            Add(candidates, new RawCandidate(title, paragraph, "Detected heading", 0, null, classification.Kind,
                classification.Confidence, classification.Reason, classification.Recommended,
                Priority(classification.Confidence, false), IsChapterHeading(title)));
        }
    }

    private static Classification Classify(string title, int readingOrder, int paragraphCount, bool hasChildren, int peerCount,
        bool fromBookmark, string? parentTitle, bool hasExplicitChapterSequence, bool insideFrontMatter, bool insideBackMatter)
    {
        var clean = CleanTitle(title);
        var relativePosition = paragraphCount <= 1 ? 0 : (double)readingOrder / (paragraphCount - 1);
        if (insideBackMatter)
            return new(ReadingSectionKind.BackMatter, CandidateConfidence.Medium, "This heading occurs inside a back-matter section, so it remains reference material rather than a learning chapter.", true);
        if (insideFrontMatter)
            return new(ReadingSectionKind.FrontMatter, CandidateConfidence.Medium, "This entry is nested within a front-matter branch, so it remains readable without becoming a learning chapter.", true);
        if (PartHeading().IsMatch(clean))
            return new(ReadingSectionKind.Part, CandidateConfidence.High, "The heading explicitly identifies a part or section.", true);
        if (IsChapterHeading(clean))
            return new(ReadingSectionKind.Chapter, CandidateConfidence.High, "The heading explicitly identifies a numbered or named chapter.", true);
        if (AboutAuthorHeading().IsMatch(clean) && relativePosition < .25)
            return new(ReadingSectionKind.FrontMatter, CandidateConfidence.High, "This author information occurs before the main reading sections.", true);
        if (BackMatterHeading().IsMatch(clean) || (AcknowledgementsHeading().IsMatch(clean) && relativePosition > .65))
            return new(ReadingSectionKind.BackMatter, CandidateConfidence.High, "The heading is conventionally used for material after the main chapters.", true);
        if (AmbiguousOpeningHeading().IsMatch(clean))
            return new(ReadingSectionKind.FrontMatter, CandidateConfidence.Medium, "This opening is often front matter, but some books treat it as a chapter; verify the classification.", true);
        if (ConclusionHeading().IsMatch(clean))
            return new(ReadingSectionKind.Chapter, CandidateConfidence.High, "The heading explicitly identifies the book's conclusion.", true);
        if (FrontMatterHeading().IsMatch(clean) || (AcknowledgementsHeading().IsMatch(clean) && relativePosition < .35))
            return new(ReadingSectionKind.FrontMatter, CandidateConfidence.High, "The heading and its source position indicate front matter.", true);
        if (!string.IsNullOrWhiteSpace(parentTitle) && BackMatterHeading().IsMatch(CleanTitle(parentTitle)))
            return new(ReadingSectionKind.BackMatter, CandidateConfidence.Medium, "This entry is nested under back matter, so it remains readable without becoming a learning chapter.", true);
        if (hasChildren)
            return new(ReadingSectionKind.Part, CandidateConfidence.Medium, "This bookmark contains nested entries, so it is likely a grouping section.", true);
        if (!string.IsNullOrWhiteSpace(parentTitle) && IsChapterHeading(CleanTitle(parentTitle)))
            return new(ReadingSectionKind.Part, CandidateConfidence.Low, "This is nested under an explicitly identified chapter, so it is likely an internal subsection rather than a separate learning chapter.", false);
        if (!string.IsNullOrWhiteSpace(parentTitle) && PartHeading().IsMatch(CleanTitle(parentTitle)))
            return new(ReadingSectionKind.Chapter, CandidateConfidence.Medium, "This leaf entry is nested beneath an explicitly identified part or section.", true);
        if (hasExplicitChapterSequence)
            return new(ReadingSectionKind.Chapter, CandidateConfidence.Low, "The document has a consistent explicit chapter sequence, but this peer bookmark does not identify itself as a chapter; verify before including it.", false);
        if (peerCount >= 2)
            return new(ReadingSectionKind.Chapter, CandidateConfidence.Medium,
                fromBookmark ? "This leaf bookmark is one of several peers at the same hierarchy level." : "This heading is one of several similarly placed heading candidates.", true);
        return new(ReadingSectionKind.Chapter, CandidateConfidence.Low,
            fromBookmark ? "This leaf bookmark may be a chapter, but the document provides limited structural evidence." : "This looks like a heading, but the document provides limited structural evidence.", false);
    }

    private static Paragraph? FindBookmarkParagraph(
        IReadOnlyList<Paragraph> paragraphs,
        string title,
        int pageNumber,
        ContentsEvidence? contents)
    {
        var normalizedTitle = Normalize(title);
        var sourceParagraphs = contents is null
            ? paragraphs
            : paragraphs.Where(x => x.ReadingOrder < contents.Heading.ReadingOrder
                || x.ReadingOrder > contents.EndReadingOrder).ToList();
        var nearby = sourceParagraphs.Where(x => x.PageNumber >= pageNumber && x.PageNumber <= pageNumber + 1).ToList();
        var local = BestTitleMatch(nearby, normalizedTitle);
        if (local is not null) return local;

        // Some PDFs have stale or offset bookmark destinations. Resolve a textual match globally rather
        // than attaching the bookmark to an unrelated paragraph near the bad destination.
        return BestTitleMatch(sourceParagraphs, normalizedTitle);
    }

    private static Paragraph? BestTitleMatch(IEnumerable<Paragraph> source, string normalizedTitle)
        => source.Select(paragraph => (Paragraph: paragraph, Text: Normalize(paragraph.Text)))
            .Where(item => TitlesOverlap(ComparableTitle(item.Text), ComparableTitle(normalizedTitle)))
            .OrderBy(item => Math.Abs(ComparableTitle(item.Text).Length - ComparableTitle(normalizedTitle).Length))
            .ThenBy(item => item.Text.Length)
            .Select(item => item.Paragraph)
            .FirstOrDefault();

    private static string ComparableTitle(string value) => LeadingArticle().Replace(value, string.Empty);

    private static void AddContentsMatches(
        IReadOnlyList<Paragraph> paragraphs,
        IDictionary<Guid, RawCandidate> candidates,
        IReadOnlyList<RawCandidate> bookmarkCandidates,
        ContentsEvidence? contents,
        bool hasExplicitChapterSequence,
        IReadOnlySet<Guid> runningMarginParagraphIds)
    {
        if (contents is null) return;
        foreach (var title in contents.Entries)
        {
            var normalized = Normalize(title);
            var eligible = paragraphs.Where(x => x.ReadingOrder > contents.EndReadingOrder
                && !ContentsEntry().IsMatch(x.Text.Trim())
                && (Normalize(x.Text).StartsWith(normalized, StringComparison.Ordinal) || x.Text.Length <= 140));
            var match = BestTitleMatch(eligible, normalized);
            if (match is null) continue;
            if (OverlapsBookmarkBoundary(match, title, bookmarkCandidates)) continue;
            if (candidates.Values.Any(candidate => candidate.Recommended
                && ComparableTitle(Normalize(candidate.Title))
                    .Equals(ComparableTitle(normalized), StringComparison.Ordinal))) continue;
            var classification = Classify(title, match.ReadingOrder, paragraphs.Count, false, contents.Entries.Count, false, null,
                hasExplicitChapterSequence, false, false);
            if (classification.Kind == ReadingSectionKind.Chapter && !classification.Recommended)
                classification = new(ReadingSectionKind.Chapter, CandidateConfidence.Medium,
                    "This source heading is explicitly listed in the document's contents.", true);
            if (classification.Kind == ReadingSectionKind.Chapter
                && match.PageNumber <= Math.Max(2, (int)Math.Floor(paragraphs[^1].PageNumber * .1)))
                classification = new(ReadingSectionKind.FrontMatter, CandidateConfidence.Medium,
                    "This unnumbered contents entry occurs before the main body; verify the front-matter classification.", true);
            Add(candidates, new RawCandidate(title, match, "Contents", 0, null, classification.Kind,
                classification.Confidence, "Matched a contents entry to extracted text; verify the proposed boundary.",
                classification.Recommended, Priority(classification.Confidence, false) + 1, IsChapterHeading(title)));
        }
    }

    private static ContentsEvidence? FindContentsEvidence(IReadOnlyList<Paragraph> paragraphs)
    {
        var heading = paragraphs.FirstOrDefault(x => x.PageNumber <= Math.Min(40, paragraphs[^1].PageNumber)
            && ContentsStartHeading().IsMatch(x.Text.Trim()));
        if (heading is null) return null;
        var contentsWindow = paragraphs.Where(x => x.ReadingOrder >= heading.ReadingOrder
                && x.PageNumber <= heading.PageNumber + 10).ToList();
        var parsed = contentsWindow
            .SelectMany(x => ContentsInlineEntry().Matches(x.Text.Trim()).Cast<Match>()
                .Select(match => (Paragraph: x, Match: match)))
            .ToList();
        var entries = parsed.Select(x => CleanContentsTitle(x.Match.Groups["title"].Value))
            .Where(x => x.Length is >= 3 and <= 120)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var endReadingOrder = parsed.Count == 0 ? heading.ReadingOrder : parsed.Max(x => x.Paragraph.ReadingOrder);
        for (var index = 1; index < contentsWindow.Count; index++)
        {
            if (!LooksLikeSubstantiveProse(contentsWindow[index])) continue;
            var previous = contentsWindow[index - 1];
            endReadingOrder = Math.Max(endReadingOrder,
                LooksLikeStructuralHeading(previous) ? previous.ReadingOrder - 1 : contentsWindow[index].ReadingOrder - 1);
            break;
        }
        return new ContentsEvidence(heading, endReadingOrder, entries);
    }

    private static bool IsContentsMention(
        Paragraph paragraph,
        string title,
        IReadOnlyList<Paragraph> paragraphs,
        ContentsEvidence? contents)
    {
        if (contents is null || paragraph.ReadingOrder < contents.Heading.ReadingOrder) return false;
        return paragraph.ReadingOrder <= contents.EndReadingOrder;
    }

    private static bool ShouldFillStructuralGap(
        Paragraph paragraph,
        IReadOnlyList<Paragraph> paragraphs,
        IReadOnlyList<RawCandidate> chapterAnchors)
    {
        if (chapterAnchors.Count < 2) return true;
        if (!HasSubstantiveContentAfter(paragraph, paragraphs)) return false;

        var orders = chapterAnchors.Select(x => x.Paragraph.ReadingOrder).Distinct().Order().ToList();
        var gaps = orders.Zip(orders.Skip(1), (left, right) => right - left).Where(x => x > 0).Order().ToList();
        if (gaps.Count == 0) return false;
        var medianGap = gaps[gaps.Count / 2];
        var left = orders.LastOrDefault(x => x < paragraph.ReadingOrder, int.MinValue);
        var right = orders.FirstOrDefault(x => x > paragraph.ReadingOrder, int.MaxValue);
        if (left == int.MinValue || right == int.MaxValue) return false;
        var minimumSeparation = Math.Max(2, medianGap / 4);
        return right - left >= Math.Max(6, (int)Math.Ceiling(medianGap * 1.5))
            && paragraph.ReadingOrder - left >= minimumSeparation
            && right - paragraph.ReadingOrder >= minimumSeparation;
    }

    private static bool HasSubstantiveContentAfter(Paragraph heading, IReadOnlyList<Paragraph> paragraphs)
    {
        foreach (var paragraph in paragraphs.Where(x => x.ReadingOrder > heading.ReadingOrder).Take(6))
        {
            var title = CleanTitle(paragraph.Text);
            if (IsStrongHeading(title, paragraph)) return false;
            if (LooksLikeSubstantiveProse(paragraph)) return true;
        }
        return false;
    }

    private static bool HasDistributedStandaloneStructure(
        IReadOnlyList<Paragraph> headings,
        IReadOnlyList<Paragraph> paragraphs)
    {
        if (headings.Count < 2 || paragraphs.Count < 3) return false;

        var firstOrder = paragraphs[0].ReadingOrder;
        var span = Math.Max(1, paragraphs[^1].ReadingOrder - firstOrder);
        var substantive = headings.Where(x => HasSubstantiveContentAfter(x, paragraphs)).ToList();
        if (substantive.Count < 2) return false;

        // Edge-only display matter (title pages, colophons and advertisements) can
        // contain several heading-shaped lines. A usable unnumbered chapter pattern
        // must also place at least one substantive opening within the body.
        return substantive.Any(x =>
        {
            var relative = (double)(x.ReadingOrder - firstOrder) / span;
            return relative is >= .15 and <= .85;
        });
    }

    private static bool IsPossibleFirstOpening(Paragraph paragraph, IReadOnlyList<Paragraph> paragraphs)
    {
        if (PageNumberAtMargin().IsMatch(paragraph.Text)) return false;
        var normalized = RunningMarginDetector.Normalize(paragraph.Text);
        if (normalized.Length < 8 || !HasSubstantiveContentAfter(paragraph, paragraphs)) return false;

        var exactMatches = paragraphs.Where(x =>
            RunningMarginDetector.Normalize(x.Text).Equals(normalized, StringComparison.Ordinal)).ToList();
        if (exactMatches.Count < 3) return false;
        var firstMatching = exactMatches[0];
        return firstMatching?.Id == paragraph.Id;
    }

    private static bool OverlapsBookmarkBoundary(Paragraph paragraph, string title, IReadOnlyList<RawCandidate> bookmarkCandidates)
    {
        var normalized = Normalize(title);
        return bookmarkCandidates.Any(bookmark =>
            Math.Abs(bookmark.Paragraph.ReadingOrder - paragraph.ReadingOrder) <= 2
            && Math.Abs(bookmark.Paragraph.PageNumber - paragraph.PageNumber) <= 1
            && TitlesOverlap(normalized, Normalize(bookmark.Title)));
    }

    private static bool TitlesOverlap(string left, string right)
    {
        if (left.Length < 3 || right.Length < 3) return false;
        return left.Equals(right, StringComparison.Ordinal)
            || (left.Length >= 8 && right.Contains(left, StringComparison.Ordinal))
            || (right.Length >= 8 && left.Contains(right, StringComparison.Ordinal));
    }

    private static bool IsInsideBackMatter(Paragraph paragraph, IReadOnlyList<RawCandidate> bookmarkCandidates)
    {
        var enclosing = bookmarkCandidates.Where(x => x.Paragraph.ReadingOrder <= paragraph.ReadingOrder)
            .OrderBy(x => x.Paragraph.ReadingOrder).ThenBy(x => x.Level).LastOrDefault();
        return enclosing?.Kind == ReadingSectionKind.BackMatter;
    }

    private static bool LooksLikeSubstantiveProse(Paragraph paragraph)
    {
        var words = paragraph.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 8) return false;
        var sentenceMarks = paragraph.Text.Count(character => character is '.' or '!' or '?');
        var lowercaseStarts = words.Count(word => word.Any(char.IsLetter) && char.IsLower(word.First(char.IsLetter)));
        return sentenceMarks > 0 || lowercaseStarts >= Math.Max(3, words.Length / 3);
    }

    private static bool IsStrongHeading(string title, Paragraph paragraph) =>
        (PartHeading().IsMatch(title)
            && (ExactPartHeading().IsMatch(title) || LooksLikeStandaloneHeading(title, paragraph)))
        || ExactConventionalHeading().IsMatch(title)
        || IsStructuredChapterHeading(title, paragraph);

    private static bool IsStructuredChapterHeading(string title, Paragraph paragraph) =>
        NamedChapterHeading().IsMatch(title)
        || (BareNumberedHeading().IsMatch(title) && LooksLikeStandaloneHeading(title, paragraph));

    private static bool IsProtectedStructuralHeading(string title) =>
        NamedChapterHeading().IsMatch(title)
        || PartHeading().IsMatch(title)
        || NonNumericStrongHeading().IsMatch(title);

    private static bool IsChapterHeading(string title) =>
        NamedChapterHeading().IsMatch(title) || BareNumberedHeading().IsMatch(title);

    private static bool LooksLikeStandaloneHeading(string value, Paragraph paragraph)
    {
        if (value.EndsWith('.') || value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 12) return false;
        var letters = value.Where(char.IsLetter).ToList();
        if (letters.Count < 4) return false;
        var allCaps = letters.All(char.IsUpper);
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var significantWords = words.Where(word => word.Any(char.IsLetter) && word.Count(char.IsLetter) >= 4).ToList();
        var titleCase = words.Length <= 8 && significantWords.Count >= 2
            && significantWords.All(word => char.IsUpper(word.First(char.IsLetter)));
        return paragraph.PageParagraphIndex <= 2 && (allCaps || titleCase);
    }

    private static List<RawCandidate> RefineWithNeighbours(
        IReadOnlyList<RawCandidate> ordered,
        IReadOnlyList<Paragraph> paragraphs,
        bool hasExplicitChapterSequence)
    {
        var refined = new List<RawCandidate>(ordered.Count);
        for (var index = 0; index < ordered.Count; index++)
        {
            var candidate = ordered[index];
            var previous = index > 0 ? ordered[index - 1] : null;
            var immediateNext = index + 1 < ordered.Count ? ordered[index + 1] : null;
            var nextExplicitIndex = Enumerable.Range(index + 1, ordered.Count - index - 1)
                .FirstOrDefault(position => ordered[position].ExplicitChapter, -1);
            if (!candidate.ExplicitChapter
                && candidate.Kind is ReadingSectionKind.Part or ReadingSectionKind.Chapter
                && nextExplicitIndex > index + 1
                && ordered[nextExplicitIndex].Paragraph.PageNumber - candidate.Paragraph.PageNumber is >= 0 and <= 1
                && ordered.Skip(index + 1).Take(nextExplicitIndex - index - 1)
                    .All(item => !item.ExplicitChapter && item.Paragraph.PageNumber == candidate.Paragraph.PageNumber)
                && !paragraphs.Any(paragraph => paragraph.ReadingOrder > candidate.Paragraph.ReadingOrder
                    && paragraph.ReadingOrder < ordered[nextExplicitIndex].Paragraph.ReadingOrder
                    && LooksLikeSubstantiveProse(paragraph)
                    && !ordered.Any(item => item.Paragraph.Id == paragraph.Id)))
            {
                // A part display is commonly split into a short label and a subtitle before the first
                // numbered chapter. Keep one container boundary, using the first line as its title.
                refined.Add(candidate with
                {
                    Kind = ReadingSectionKind.Part,
                    Confidence = CandidateConfidence.High,
                    Recommended = true,
                    Reason = "This heading begins a multi-line part display immediately before the next chapter."
                });
                index = nextExplicitIndex - 1;
                continue;
            }
            if (!candidate.ExplicitChapter
                && candidate.Kind == ReadingSectionKind.Chapter
                && previous?.Kind == ReadingSectionKind.Part
                && previous.Paragraph.PageNumber == candidate.Paragraph.PageNumber
                && immediateNext?.Kind == ReadingSectionKind.Chapter
                && immediateNext.Paragraph.PageNumber == candidate.Paragraph.PageNumber
                && !paragraphs.Any(x => x.ReadingOrder > previous.Paragraph.ReadingOrder
                    && x.ReadingOrder < immediateNext.Paragraph.ReadingOrder
                    && LooksLikeSubstantiveProse(x)))
            {
                // A part title is often split into "Part One" and a subtitle immediately before the
                // first real chapter. Keep the explicit part as the container and avoid a duplicate,
                // review-gated boundary for its subtitle.
                continue;
            }
            var enclosingPart = ordered.Take(index).LastOrDefault(x => x.Kind == ReadingSectionKind.Part);
            if (!candidate.ExplicitChapter
                && candidate.Kind == ReadingSectionKind.Chapter
                && !candidate.Recommended
                && enclosingPart?.Paragraph.PageNumber == candidate.Paragraph.PageNumber
                && HasSubstantiveContentAfter(candidate.Paragraph, paragraphs))
            {
                candidate = candidate with
                {
                    Confidence = CandidateConfidence.Medium,
                    Recommended = true,
                    Reason = "This standalone heading begins substantive reading immediately beneath a part container."
                };
            }
            if (!hasExplicitChapterSequence)
            {
                refined.Add(candidate);
                continue;
            }
            var next = ordered.Skip(index + 1).FirstOrDefault(x => x.ExplicitChapter);
            var chapterBefore = ordered.Take(index).Any(x => x.ExplicitChapter);
            IReadOnlyList<Paragraph> interveningParagraphs = next is null
                ? []
                : paragraphs.Where(paragraph => paragraph.ReadingOrder > candidate.Paragraph.ReadingOrder
                    && paragraph.ReadingOrder < next.Paragraph.ReadingOrder).ToList();
            var hasSubstantiveContent = interveningParagraphs.Any(paragraph => !LooksLikeStructuralHeading(paragraph));
            if (candidate.Kind == ReadingSectionKind.Chapter && !candidate.ExplicitChapter && next is not null
                && candidate.Paragraph.PageParagraphIndex <= 1
                && next.Paragraph.PageNumber - candidate.Paragraph.PageNumber is >= 0 and <= 2
                && !hasSubstantiveContent)
            {
                candidate = candidate with
                {
                    Kind = ReadingSectionKind.Part,
                    Confidence = CandidateConfidence.Medium,
                    Recommended = true,
                    Reason = chapterBefore
                        ? "This standalone heading sits between numbered chapters and immediately precedes the next chapter, indicating a section divider."
                        : "This standalone heading immediately precedes a numbered chapter sequence, indicating a section divider."
                };
            }
            refined.Add(candidate);
        }
        return refined;
    }

    private static bool LooksLikeStructuralHeading(Paragraph paragraph)
    {
        if (paragraph.Text.Length is < 3 or > 140) return false;
        var title = CleanTitle(paragraph.Text);
        return IsStrongHeading(title, paragraph) || LooksLikeStandaloneHeading(title, paragraph);
    }

    private static void Add(IDictionary<Guid, RawCandidate> candidates, RawCandidate candidate)
    {
        if (!candidates.TryGetValue(candidate.Paragraph.Id, out var existing) || candidate.Priority > existing.Priority)
            candidates[candidate.Paragraph.Id] = candidate;
    }

    private static HashSet<string> ExpandBookmarkBranches(
        IReadOnlyList<BookmarkStructure> bookmarks,
        Func<string, bool> startsBranch)
    {
        var branchTitles = bookmarks
            .Where(bookmark => startsBranch(CleanTitle(bookmark.Title)))
            .Select(bookmark => Normalize(bookmark.Title))
            .ToHashSet(StringComparer.Ordinal);
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var bookmark in bookmarks.Where(bookmark => bookmark.ParentTitle is not null))
            {
                if (!branchTitles.Contains(Normalize(bookmark.ParentTitle!))) continue;
                changed |= branchTitles.Add(Normalize(bookmark.Title));
            }
        }
        return branchTitles;
    }

    private static int Priority(CandidateConfidence confidence, bool bookmark) => (confidence switch
    {
        CandidateConfidence.High => 30,
        CandidateConfidence.Medium => 20,
        _ => 10
    }) + (bookmark ? 3 : 0);

    private static string Normalize(string value) => NonAlphaNumeric().Replace(value.ToLowerInvariant(), " ").Trim();
    private static string CleanTitle(string value) => Space().Replace(value.Trim(), " ").Trim('.', '·', '-', '–', '—', ' ');
    private static string CleanContentsTitle(string value) =>
        CleanTitle(ContentsHeadingPrefix().Replace(value.Trim(), string.Empty));
    private static string Preview(string value) => value.Length <= 150 ? value : value[..147] + "…";
    private sealed record Classification(ReadingSectionKind Kind, CandidateConfidence Confidence, string Reason, bool Recommended);
    private sealed record ContentsEvidence(Paragraph Heading, int EndReadingOrder, IReadOnlyList<string> Entries);
    private sealed record EmbeddedHeading(string Title, string Label, int Number, Paragraph Paragraph);
    private sealed record VisualLine(int PageNumber, string Title, double PointSize, double Y);
    private sealed record VisualHeading(string Title, double PointSize, double Y, Paragraph Paragraph, bool MatchesChapterScale);
    private sealed record RawCandidate(string Title, Paragraph Paragraph, string Source, int Level, string? ParentTitle,
        ReadingSectionKind Kind, CandidateConfidence Confidence, string Reason, bool Recommended, int Priority, bool ExplicitChapter);

    [GeneratedRegex(@"^chapter\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NamedChapterHeading();
    [GeneratedRegex(@"^(?:\d+|[ivxlcdm]+)[\s.:\p{Pd}]+(?<title>\p{L}.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex BareNumberedHeading();
    [GeneratedRegex(@"^(?:chapter\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b|title page\b|copyright\b|dedication\b|epigraph\b|table of contents\b|contents\b|foreword\b|preface\b|prologue\b|introduction\b|epilogue\b|afterword\b|appendix\b|notes$|endnotes\b|bibliography\b|references$|index$|glossary\b|further reading\b|about the author\b|acknowledg(?:e)?ments\b)", RegexOptions.IgnoreCase)]
    private static partial Regex NonNumericStrongHeading();
    [GeneratedRegex(@"^(?:table\s+of\s+contents|contents|index)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ContentsStartHeading();

    [GeneratedRegex(@"(?:^\s*\d+\b|\b\d+\s*[,.:;\p{Pd}]?\s*$)")]
    private static partial Regex PageNumberAtMargin();

    [GeneratedRegex(@"^(?:chapter\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b|(?:\d+|[ivxlcdm]+)[\s.:—-]+\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterHeading();
    [GeneratedRegex(@"^(?:part|section|book)\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PartHeading();
    [GeneratedRegex(@"^(?:part|section|book)\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExactPartHeading();
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?<label>\p{L}{3,20})\s+(?<number>[1-9]\d*)\s*:\s*(?<title>.+?)(?=\s+(?:TM\b|--\s*\p{L}))", RegexOptions.IgnoreCase)]
    private static partial Regex EmbeddedNumberedLabelHeading();
    [GeneratedRegex(@"^\p{L}{3,20}\s+[1-9]\d*\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex VisualNumberedLabelHeading();
    [GeneratedRegex(@"^(?:title page|copyright|dedication|epigraph|table of contents|contents|foreword|preface)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FrontMatterHeading();
    [GeneratedRegex(@"^(?:title page|copyright|dedication|epigraph|table of contents|contents|foreword|preface|prologue|introduction|epilogue|afterword|appendix(?:\s+[a-z0-9]+)?|notes|endnotes|bibliography|references|index|glossary|further reading|about the author|acknowledg(?:e)?ments)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExactConventionalHeading();
    [GeneratedRegex(@"^(?:introduction|prologue)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AmbiguousOpeningHeading();
    [GeneratedRegex(@"^conclusion\b", RegexOptions.IgnoreCase)]
    private static partial Regex ConclusionHeading();
    [GeneratedRegex(@"^(?:epilogue|afterword|appendix|notes|endnotes|bibliography|references|index|glossary|further reading|about the author|contributors)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BackMatterHeading();
    [GeneratedRegex(@"^about the author\b", RegexOptions.IgnoreCase)]
    private static partial Regex AboutAuthorHeading();
    [GeneratedRegex(@"^acknowledg(?:e)?ments\b", RegexOptions.IgnoreCase)]
    private static partial Regex AcknowledgementsHeading();
    [GeneratedRegex(@"^(?:(?:chapter|part|section|book)\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b|(?:\d+|[ivxlcdm]+)[\s.:—-]+\p{L}|title page\b|copyright\b|dedication\b|epigraph\b|table of contents\b|contents$|foreword\b|preface\b|prologue\b|introduction\b|epilogue\b|afterword\b|appendix\b|notes$|endnotes\b|bibliography\b|references$|index$|glossary\b|further reading\b|about the author\b|acknowledg(?:e)?ments\b)", RegexOptions.IgnoreCase)]
    private static partial Regex StrongHeading();
    [GeneratedRegex(@"^(table\s+of\s+contents|contents|index)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ContentsHeading();
    [GeneratedRegex(@"^(?<title>.+?)(?:\.{2,}|\s+)(?<page>\d{1,4})$")]
    private static partial Regex ContentsEntry();
    [GeneratedRegex(@"(?<title>.{3,120}?)\s*\.{2,}\s*(?<page>\d{1,4})(?=\s|$)")]
    private static partial Regex ContentsInlineEntry();
    [GeneratedRegex(@"^(?:table\s+of\s+contents|contents|index)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex ContentsHeadingPrefix();
    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonAlphaNumeric();
    [GeneratedRegex(@"^(?:a|an|the)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingArticle();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}

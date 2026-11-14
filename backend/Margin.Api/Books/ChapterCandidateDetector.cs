using System.Text.RegularExpressions;
using Margin.Api.Domain;
using UglyToad.PdfPig;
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
        return Detect(paragraphs, bookmarks, RunningMarginDetector.Detect(paragraphs));
    }

    // Public to make the structure classifier testable with clearly synthetic book fixtures.
    public IReadOnlyList<ChapterCandidateDto> Detect(IReadOnlyList<Paragraph> paragraphs, IReadOnlyList<BookmarkStructure> bookmarks)
        => Detect(paragraphs, bookmarks, new HashSet<Guid>());

    public IReadOnlyList<ChapterCandidateDto> Detect(
        IReadOnlyList<Paragraph> paragraphs,
        IReadOnlyList<BookmarkStructure> bookmarks,
        IReadOnlySet<Guid> runningMarginParagraphIds)
    {
        if (paragraphs.Count == 0) return [];
        var candidates = new Dictionary<Guid, RawCandidate>();
        var validBookmarks = bookmarks.Where(x => x.PageNumber >= 1 && !string.IsNullOrWhiteSpace(x.Title)).ToList();
        var frontMatterBranches = ExpandBookmarkBranches(validBookmarks,
            title => FrontMatterHeading().IsMatch(title) || AmbiguousOpeningHeading().IsMatch(title));
        var backMatterBranches = ExpandBookmarkBranches(validBookmarks, title => BackMatterHeading().IsMatch(title));
        var hasExplicitChapterSequence = validBookmarks.Count(x => IsChapterHeading(CleanTitle(x.Title))) >= 2
            || paragraphs.Count(x => !runningMarginParagraphIds.Contains(x.Id) && IsStructuredChapterHeading(CleanTitle(x.Text), x)) >= 2;

        if (validBookmarks.Count > 0)
        {
            var peerCounts = validBookmarks.GroupBy(x => x.Level).ToDictionary(x => x.Key, x => x.Count());
            foreach (var bookmark in validBookmarks)
            {
                var paragraph = FindBookmarkParagraph(paragraphs, bookmark.Title, bookmark.PageNumber);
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
        var contents = FindContentsEvidence(paragraphs);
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
        var chapterAnchors = bookmarkCandidates
            .Where(x => x.Kind == ReadingSectionKind.Chapter && x.Recommended)
            .OrderBy(x => x.Paragraph.ReadingOrder)
            .ToList();
        foreach (var paragraph in possible)
        {
            var title = CleanTitle(paragraph.Text);
            var strongHeading = IsStrongHeading(title, paragraph);
            var enclosingBackMatter = IsInsideBackMatter(paragraph, bookmarkCandidates);
            if (IsContentsMention(paragraph, title, paragraphs, contents)) continue;
            if (OverlapsBookmarkBoundary(paragraph, title, bookmarkCandidates)) continue;
            if (!strongHeading && !ShouldFillStructuralGap(paragraph, paragraphs, chapterAnchors)) continue;
            if (!enclosingBackMatter && BareNumberedHeading().IsMatch(title) && !NamedChapterHeading().IsMatch(title)
                && !ShouldFillStructuralGap(paragraph, paragraphs, chapterAnchors)) continue;

            var structuralPeers = strongHeading ? 0 : standaloneCount;
            var classification = Classify(title, paragraph.ReadingOrder, paragraphs.Count, false, structuralPeers, false, null,
                hasExplicitChapterSequence, false, enclosingBackMatter);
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
        if (BackMatterHeading().IsMatch(clean) || (AcknowledgementsHeading().IsMatch(clean) && relativePosition > .65))
            return new(ReadingSectionKind.BackMatter, CandidateConfidence.High, "The heading is conventionally used for material after the main chapters.", true);
        if (AmbiguousOpeningHeading().IsMatch(clean))
            return new(ReadingSectionKind.FrontMatter, CandidateConfidence.Medium, "This opening is often front matter, but some books treat it as a chapter; verify the classification.", true);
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

    private static Paragraph? FindBookmarkParagraph(IReadOnlyList<Paragraph> paragraphs, string title, int pageNumber)
    {
        var normalizedTitle = Normalize(title);
        var nearby = paragraphs.Where(x => x.PageNumber >= pageNumber && x.PageNumber <= pageNumber + 1).ToList();
        if (nearby.Count == 0) return null;
        return nearby.FirstOrDefault(x => Normalize(x.Text).Equals(normalizedTitle, StringComparison.Ordinal))
            ?? nearby.FirstOrDefault(x => Normalize(x.Text).StartsWith(normalizedTitle, StringComparison.Ordinal))
            ?? nearby.FirstOrDefault(x => Normalize(x.Text).Contains(normalizedTitle, StringComparison.Ordinal))
            ?? nearby[0];
    }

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
            var match = paragraphs.FirstOrDefault(x => x.ReadingOrder > contents.EndReadingOrder
                && (!runningMarginParagraphIds.Contains(x.Id)
                    || IsProtectedStructuralHeading(CleanTitle(x.Text))
                    || IsPossibleFirstOpening(x, paragraphs))
                && !ContentsEntry().IsMatch(x.Text.Trim())
                && Normalize(x.Text).StartsWith(normalized, StringComparison.Ordinal));
            if (match is null) continue;
            if (OverlapsBookmarkBoundary(match, title, bookmarkCandidates)) continue;
            var classification = Classify(title, match.ReadingOrder, paragraphs.Count, false, contents.Entries.Count, false, null,
                hasExplicitChapterSequence, false, false);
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
            .Select(x => (Paragraph: x, Match: ContentsEntry().Match(x.Text.Trim())))
            .Where(x => x.Match.Success)
            .ToList();
        var entries = parsed.Select(x => CleanTitle(x.Match.Groups["title"].Value))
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
        NonNumericStrongHeading().IsMatch(title) || IsStructuredChapterHeading(title, paragraph);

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
        if (!hasExplicitChapterSequence) return ordered.ToList();
        var refined = new List<RawCandidate>(ordered.Count);
        for (var index = 0; index < ordered.Count; index++)
        {
            var candidate = ordered[index];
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
    private static string Preview(string value) => value.Length <= 150 ? value : value[..147] + "…";
    private sealed record Classification(ReadingSectionKind Kind, CandidateConfidence Confidence, string Reason, bool Recommended);
    private sealed record ContentsEvidence(Paragraph Heading, int EndReadingOrder, IReadOnlyList<string> Entries);
    private sealed record RawCandidate(string Title, Paragraph Paragraph, string Source, int Level, string? ParentTitle,
        ReadingSectionKind Kind, CandidateConfidence Confidence, string Reason, bool Recommended, int Priority, bool ExplicitChapter);

    [GeneratedRegex(@"^chapter\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NamedChapterHeading();
    [GeneratedRegex(@"^(?:\d+|[ivxlcdm]+)[\s.:\p{Pd}]+(?<title>\p{L}.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex BareNumberedHeading();
    [GeneratedRegex(@"^(?:(?:chapter|part|section|book)\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b|title page\b|copyright\b|dedication\b|epigraph\b|table of contents\b|contents\b|foreword\b|preface\b|prologue\b|introduction\b|epilogue\b|afterword\b|appendix\b|notes$|endnotes\b|bibliography\b|references$|index$|glossary\b|further reading\b|about the author\b|acknowledg(?:e)?ments\b)", RegexOptions.IgnoreCase)]
    private static partial Regex NonNumericStrongHeading();
    [GeneratedRegex(@"^(?:table\s+of\s+contents|contents)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ContentsStartHeading();

    [GeneratedRegex(@"(?:^\s*\d+\b|\b\d+\s*[,.:;\p{Pd}]?\s*$)")]
    private static partial Regex PageNumberAtMargin();

    [GeneratedRegex(@"^(?:chapter\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b|(?:\d+|[ivxlcdm]+)[\s.:—-]+\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterHeading();
    [GeneratedRegex(@"^(?:part|section|book)\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PartHeading();
    [GeneratedRegex(@"^(?:title page|copyright|dedication|epigraph|table of contents|contents|foreword|preface)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FrontMatterHeading();
    [GeneratedRegex(@"^(?:introduction|prologue)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AmbiguousOpeningHeading();
    [GeneratedRegex(@"^(?:epilogue|afterword|appendix|notes|endnotes|bibliography|references|index|glossary|further reading|about the author|contributors)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BackMatterHeading();
    [GeneratedRegex(@"^acknowledg(?:e)?ments\b", RegexOptions.IgnoreCase)]
    private static partial Regex AcknowledgementsHeading();
    [GeneratedRegex(@"^(?:(?:chapter|part|section|book)\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\b|(?:\d+|[ivxlcdm]+)[\s.:—-]+\p{L}|title page\b|copyright\b|dedication\b|epigraph\b|table of contents\b|contents$|foreword\b|preface\b|prologue\b|introduction\b|epilogue\b|afterword\b|appendix\b|notes$|endnotes\b|bibliography\b|references$|index$|glossary\b|further reading\b|about the author\b|acknowledg(?:e)?ments\b)", RegexOptions.IgnoreCase)]
    private static partial Regex StrongHeading();
    [GeneratedRegex(@"^(table\s+of\s+contents|contents)$", RegexOptions.IgnoreCase)]
    private static partial Regex ContentsHeading();
    [GeneratedRegex(@"^(?<title>.+?)(?:\.{2,}|\s+)(?<page>\d{1,4})$")]
    private static partial Regex ContentsEntry();
    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonAlphaNumeric();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}

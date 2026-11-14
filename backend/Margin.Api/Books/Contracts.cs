using Margin.Api.Domain;

namespace Margin.Api.Books;

public sealed record BookSummaryDto(Guid Id, string Title, string OriginalFileName, int PageCount, ProcessingStatus Status, string? Error, DateTimeOffset CreatedAt);
public sealed record ParagraphDto(Guid Id, int ReadingOrder, int PageNumber, int PageParagraphIndex, string Text);
public sealed record ParagraphLocationDto(Guid Id, int ReadingOrder, int TextLength);
public enum CandidateConfidence { High, Medium, Low }
public sealed record ChapterDto(Guid Id, int Order, string Title, bool IsFrontMatter, ReadingSectionKind Kind, int HierarchyLevel, string? ParentSectionTitle, Guid StartParagraphId, int StartReadingOrder, int EndReadingOrder, int StartPage, int EndPage, string OpeningPreview, string EndingPreview);
public sealed record ChapterCandidateDto(string Title, Guid StartParagraphId, int StartReadingOrder, int StartPage, int EndPage, string Source, ReadingSectionKind SuggestedKind, int HierarchyLevel, string? ParentTitle, CandidateConfidence Confidence, string Reason, bool Recommended, string OpeningPreview, string EndingPreview);
public sealed record ParagraphPageDto(IReadOnlyList<ParagraphDto> Items, int Total, int Page, int PageSize, int FirstPdfPage, int LastPdfPage);
public sealed record BookDetailDto(Guid Id, string Title, string OriginalFileName, int PageCount, ProcessingStatus Status, string? Error, bool HasCustomReadingMap, ContentsOrigin ContentsOrigin, IReadOnlyList<ChapterDto> Chapters, ReadingPositionDto? Position);
public sealed record ReaderDto(Guid BookId, string BookTitle, ChapterDto Chapter, IReadOnlyList<ParagraphDto> Paragraphs, ReadingPositionDto? Position);
public sealed record ChapterBoundaryRequest(string Title, Guid StartParagraphId, ReadingSectionKind Kind = ReadingSectionKind.Chapter, int HierarchyLevel = 0);
public sealed record ReplaceChaptersRequest(IReadOnlyList<ChapterBoundaryRequest> Boundaries, ContentsOrigin? Origin = null);
public sealed record ReadingSectionProposalDto(string Title, Guid StartParagraphId, int StartReadingOrder, int EndReadingOrder, int ApproximateWordCount, int StartPage, int EndPage);
public sealed record ReadingPositionDto(Guid ParagraphId, int ReadingOrder, int TextOffset, DateTimeOffset UpdatedAt);
public sealed record SaveReadingPositionRequest(Guid ParagraphId, int TextOffset, DateTimeOffset? ExpectedUpdatedAt);

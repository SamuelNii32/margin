using Margin.Api.Data;
using Margin.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Margin.Api.Books;

public static class BookQueries
{
    public static async Task<BookDetailDto?> DetailAsync(MarginDbContext db, Guid bookId, Guid ownerId, CancellationToken cancellationToken)
    {
        var book = await db.Books.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bookId && x.OwnerId == ownerId, cancellationToken);
        if (book is null) return null;
        var paragraphs = await db.Paragraphs.AsNoTracking().Where(x => x.BookId == bookId).OrderBy(x => x.ReadingOrder).ToListAsync(cancellationToken);
        var chapters = await db.Chapters.AsNoTracking().Where(x => x.BookId == bookId).OrderBy(x => x.Order).ToListAsync(cancellationToken);
        var savedPosition = await db.ReadingPositions.AsNoTracking().SingleOrDefaultAsync(x => x.BookId == bookId && x.OwnerId == ownerId, cancellationToken);
        var position = MapPosition(savedPosition, paragraphs);
        return new BookDetailDto(book.Id, book.Title, book.OriginalFileName, book.PageCount, book.ProcessingStatus, book.ProcessingError, book.HasCustomReadingMap, book.ContentsOrigin,
            chapters.Select(chapter => MapChapter(chapter, paragraphs)).ToList(), position);
    }

    public static ChapterDto MapChapter(Chapter chapter, IReadOnlyList<Paragraph> paragraphs)
    {
        var content = paragraphs.Where(x => x.ReadingOrder >= chapter.StartReadingOrder && x.ReadingOrder <= chapter.EndReadingOrder).ToList();
        var first = content.First();
        var last = content.Last();
        return new ChapterDto(chapter.Id, chapter.Order, chapter.Title, chapter.IsFrontMatter, chapter.Kind, chapter.HierarchyLevel, chapter.ParentSectionTitle, chapter.StartParagraphId, chapter.StartReadingOrder,
            chapter.EndReadingOrder, first.PageNumber, last.PageNumber, Preview(first.Text), Preview(last.Text));
    }

    public static ReadingPositionDto? MapPosition(ReadingPosition? position, IReadOnlyList<Paragraph> paragraphs)
    {
        if (position is null) return null;
        var paragraph = paragraphs.SingleOrDefault(x => x.Id == position.ParagraphId);
        if (paragraph is null || position.TextOffset < 0 || position.TextOffset > paragraph.Text.Length) return null;
        return new ReadingPositionDto(position.ParagraphId, paragraph.ReadingOrder, position.TextOffset, position.UpdatedAt);
    }

    private static string Preview(string value) => value.Length <= 140 ? value : value[..137] + "…";
}

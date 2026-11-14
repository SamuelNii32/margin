using Margin.Api.Data;
using Margin.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Margin.Api.Books;

public enum ContinuousReadingResult
{
    Success,
    NotFound,
    NotReady,
    NoParagraphs
}

public sealed class ChapterContentsService(MarginDbContext db)
{
    public async Task ReplaceAsync(
        Guid bookId,
        IReadOnlyList<Paragraph> paragraphs,
        IReadOnlyList<ChapterBoundaryRequest> boundaries,
        CancellationToken cancellationToken)
        => await ReplaceAsync(bookId, paragraphs, boundaries, ContentsOrigin.Detected, cancellationToken);

    public async Task ReplaceAsync(
        Guid bookId,
        IReadOnlyList<Paragraph> paragraphs,
        IReadOnlyList<ChapterBoundaryRequest> boundaries,
        ContentsOrigin origin,
        CancellationToken cancellationToken)
    {
        if (origin is not (ContentsOrigin.Detected or ContentsOrigin.Manual or ContentsOrigin.AppCreated))
            throw new ArgumentException("The contents origin is not valid for a confirmed structure.");
        // Validate and build the complete replacement before changing persisted state.
        var chapters = ChapterMapBuilder.Build(bookId, paragraphs, boundaries);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.Chapters.Where(x => x.BookId == bookId).ExecuteDeleteAsync(cancellationToken);
            db.Chapters.AddRange(chapters);
            await db.Books.Where(x => x.Id == bookId)
                .ExecuteUpdateAsync(x => x
                    .SetProperty(book => book.HasCustomReadingMap, true)
                    .SetProperty(book => book.ContentsOrigin, origin), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<ContinuousReadingResult> UseContinuousReadingAsync(
        Guid bookId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var book = await db.Books.SingleOrDefaultAsync(
                x => x.Id == bookId && x.OwnerId == ownerId,
                cancellationToken);
            if (book is null) return ContinuousReadingResult.NotFound;
            if (book.ProcessingStatus != ProcessingStatus.Ready) return ContinuousReadingResult.NotReady;

            var paragraphs = await db.Paragraphs.AsNoTracking()
                .Where(x => x.BookId == bookId)
                .OrderBy(x => x.ReadingOrder)
                .ToListAsync(cancellationToken);
            if (paragraphs.Count == 0) return ContinuousReadingResult.NoParagraphs;

            var first = paragraphs[0];
            var fallback = new Chapter
            {
                Id = BookProcessingService.ChapterId(bookId, first.Id),
                BookId = bookId,
                Order = 0,
                Title = "Full book",
                IsFrontMatter = false,
                Kind = ReadingSectionKind.Chapter,
                HierarchyLevel = 0,
                ParentSectionTitle = null,
                StartParagraphId = first.Id,
                StartReadingOrder = first.ReadingOrder,
                EndReadingOrder = paragraphs[^1].ReadingOrder
            };

            await db.Chapters.Where(x => x.BookId == bookId).ExecuteDeleteAsync(cancellationToken);
            db.Chapters.Add(fallback);
            book.HasCustomReadingMap = false;
            book.ContentsOrigin = ContentsOrigin.Continuous;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ContinuousReadingResult.Success;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }
}

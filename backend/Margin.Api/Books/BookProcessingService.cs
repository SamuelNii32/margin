using System.Security.Cryptography;
using System.Text;
using Margin.Api.Data;
using Margin.Api.Domain;
using Margin.Api.Pdf;
using Margin.Api.Storage;
using Microsoft.EntityFrameworkCore;

namespace Margin.Api.Books;

public sealed class BookProcessingService(
    MarginDbContext db,
    IDocumentStorage storage,
    IPdfTextExtractor extractor,
    TimeProvider timeProvider)
{
    public async Task ProcessAsync(Guid bookId, Guid ownerId, CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        var claimed = await db.Books
            .Where(x => x.Id == bookId && x.OwnerId == ownerId && x.ProcessingStatus != ProcessingStatus.Processing)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.ProcessingStatus, ProcessingStatus.Processing)
                .SetProperty(x => x.ProcessingStartedAt, startedAt)
                .SetProperty(x => x.ProcessingError, (string?)null), cancellationToken);
        if (claimed == 0) throw new InvalidOperationException("This book is already processing or does not exist.");

        var book = await db.Books.SingleAsync(x => x.Id == bookId && x.OwnerId == ownerId, cancellationToken);
        try
        {
            await using var source = await storage.OpenReadAsync(book.StorageKey, cancellationToken);
            var extraction = await extractor.ExtractAsync(book.Id, source, cancellationToken);

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Paragraphs.Where(x => x.BookId == bookId).ExecuteDeleteAsync(cancellationToken);
            await db.Chapters.Where(x => x.BookId == bookId).ExecuteDeleteAsync(cancellationToken);
            db.Paragraphs.AddRange(extraction.Paragraphs.Select(x => new Paragraph
            {
                Id = x.Id,
                BookId = book.Id,
                ReadingOrder = x.ReadingOrder,
                PageNumber = x.PageNumber,
                PageParagraphIndex = x.PageParagraphIndex,
                Text = x.Text
            }));

            var first = extraction.Paragraphs[0];
            db.Chapters.Add(new Chapter
            {
                Id = ChapterId(book.Id, first.Id),
                BookId = book.Id,
                Order = 0,
                Title = "Full book",
                IsFrontMatter = false,
                Kind = ReadingSectionKind.Chapter,
                StartParagraphId = first.Id,
                StartReadingOrder = first.ReadingOrder,
                EndReadingOrder = extraction.Paragraphs[^1].ReadingOrder
            });
            book.PageCount = extraction.PageCount;
            book.ProcessingStatus = ProcessingStatus.Ready;
            book.HasCustomReadingMap = false;
            book.ContentsOrigin = ContentsOrigin.Unconfirmed;
            book.ProcessedAt = timeProvider.GetUtcNow();
            book.ProcessingError = null;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            await db.Books.Where(x => x.Id == bookId && x.OwnerId == ownerId).ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.ProcessingStatus, ProcessingStatus.Failed)
                .SetProperty(x => x.ProcessingError, exception.Message), cancellationToken);
            throw;
        }
    }

    public static Guid ChapterId(Guid bookId, Guid paragraphId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"chapter:{bookId:N}:{paragraphId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

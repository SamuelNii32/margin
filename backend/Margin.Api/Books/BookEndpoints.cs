using Margin.Api.Configuration;
using Margin.Api.ChapterReviews;
using Margin.Api.Data;
using Margin.Api.Domain;
using Margin.Api.Identity;
using Margin.Api.Pdf;
using Margin.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net.Http.Headers;

namespace Margin.Api.Books;

public static class BookEndpoints
{
    public static IEndpointRouteBuilder MapBookEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/books");
        group.MapGet("/", ListBooks);
        group.MapPost("/", UploadBook).DisableAntiforgery();
        group.MapGet("/{bookId:guid}", GetBook);
        group.MapGet("/{bookId:guid}/paragraphs", GetParagraphs);
        group.MapGet("/{bookId:guid}/paragraphs/{paragraphId:guid}/location", GetParagraphLocation);
        group.MapGet("/{bookId:guid}/chapter-candidates", GetChapterCandidates);
        group.MapGet("/{bookId:guid}/reading-section-proposal", GetReadingSectionProposal);
        group.MapPost("/{bookId:guid}/retry", RetryBook);
        group.MapGet("/{bookId:guid}/pdf", GetPdf);
        group.MapPut("/{bookId:guid}/chapters", ReplaceChapters);
        group.MapPut("/{bookId:guid}/continuous-reading", UseContinuousReading);
        group.MapGet("/{bookId:guid}/chapters/{chapterId:guid}/reader", GetReader);
        group.MapPut("/{bookId:guid}/position", SavePosition);
        return endpoints;
    }

    private static async Task<IResult> ListBooks(MarginDbContext db, ICurrentUser user, CancellationToken cancellationToken)
    {
        var books = await db.Books.AsNoTracking().Where(x => x.OwnerId == user.UserId).OrderByDescending(x => x.CreatedAt)
            .Select(x => new BookSummaryDto(x.Id, x.Title, x.OriginalFileName, x.PageCount, x.ProcessingStatus, x.ProcessingError, x.CreatedAt))
            .ToListAsync(cancellationToken);
        return Results.Ok(books);
    }

    private static async Task<IResult> UploadBook(
        IFormFile file,
        string? title,
        MarginDbContext db,
        ICurrentUser user,
        IDocumentStorage storage,
        BookProcessingService processor,
        IOptions<PdfProcessingOptions> options,
        CancellationToken cancellationToken)
    {
        try { await UploadValidator.ValidateAsync(file, options.Value, cancellationToken); }
        catch (PdfValidationException exception) { return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [exception.Message] }); }

        var id = Guid.NewGuid();
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(file.FileName) : title.Trim();
        string storageKey;
        await using (var stream = file.OpenReadStream())
            storageKey = await storage.SaveAsync(user.UserId, id, stream, cancellationToken);

        var book = new Book
        {
            Id = id,
            OwnerId = user.UserId,
            Title = cleanTitle.Length > 300 ? cleanTitle[..300] : cleanTitle,
            OriginalFileName = Path.GetFileName(file.FileName),
            StorageKey = storageKey,
            FileSizeBytes = file.Length,
            ProcessingStatus = ProcessingStatus.Pending
        };
        db.Books.Add(book);
        await db.SaveChangesAsync(cancellationToken);

        try { await processor.ProcessAsync(id, user.UserId, cancellationToken); }
        catch (Exception exception) when (exception is PdfValidationException or ScannedPdfException)
        {
            return Results.UnprocessableEntity(new { bookId = id, error = exception.Message });
        }
        return Results.Created($"/api/books/{id}", await BookQueries.DetailAsync(db, id, user.UserId, cancellationToken));
    }

    private static async Task<IResult> GetBook(Guid bookId, MarginDbContext db, ICurrentUser user, CancellationToken cancellationToken)
    {
        var result = await BookQueries.DetailAsync(db, bookId, user.UserId, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> GetParagraphs(Guid bookId, string? query, int page, int pageSize, int? pdfPage, MarginDbContext db, ICurrentUser user, CancellationToken cancellationToken)
    {
        if (!await db.Books.AnyAsync(x => x.Id == bookId && x.OwnerId == user.UserId, cancellationToken)) return Results.NotFound();
        var all = db.Paragraphs.AsNoTracking().Where(x => x.BookId == bookId);
        var firstPdfPage = await all.MinAsync(x => x.PageNumber, cancellationToken);
        var lastPdfPage = await all.MaxAsync(x => x.PageNumber, cancellationToken);
        var filtered = all;
        if (pdfPage.HasValue) filtered = filtered.Where(x => x.PageNumber == pdfPage.Value);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToLower();
            filtered = filtered.Where(x => x.Text.ToLower().Contains(term));
        }
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize == 0 ? 20 : pageSize, 1, 50);
        var total = await filtered.CountAsync(cancellationToken);
        var paragraphs = await filtered.OrderBy(x => x.ReadingOrder).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new ParagraphDto(x.Id, x.ReadingOrder, x.PageNumber, x.PageParagraphIndex, x.Text)).ToListAsync(cancellationToken);
        return Results.Ok(new ParagraphPageDto(paragraphs, total, page, pageSize, firstPdfPage, lastPdfPage));
    }

    private static async Task<IResult> GetParagraphLocation(Guid bookId, Guid paragraphId, MarginDbContext db, ICurrentUser user, CancellationToken cancellationToken)
    {
        var location = await db.Paragraphs.AsNoTracking()
            .Where(x => x.BookId == bookId && x.Id == paragraphId && x.Book.OwnerId == user.UserId)
            .Select(x => new ParagraphLocationDto(x.Id, x.ReadingOrder, x.Text.Length))
            .SingleOrDefaultAsync(cancellationToken);
        return location is null ? Results.NotFound() : Results.Ok(location);
    }

    private static async Task<IResult> GetChapterCandidates(Guid bookId, MarginDbContext db, ICurrentUser user, IDocumentStorage storage, ChapterCandidateDetector detector, CancellationToken cancellationToken)
    {
        var book = await db.Books.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bookId && x.OwnerId == user.UserId, cancellationToken);
        if (book is null) return Results.NotFound();
        var paragraphs = await db.Paragraphs.AsNoTracking().Where(x => x.BookId == bookId).OrderBy(x => x.ReadingOrder).ToListAsync(cancellationToken);
        await using var pdf = await storage.OpenReadAsync(book.StorageKey, cancellationToken);
        return Results.Ok(detector.Detect(pdf, paragraphs));
    }

    private static async Task<IResult> GetReadingSectionProposal(Guid bookId, MarginDbContext db, ICurrentUser user, CancellationToken cancellationToken)
    {
        var ready = await db.Books.AsNoTracking().AnyAsync(
            x => x.Id == bookId && x.OwnerId == user.UserId && x.ProcessingStatus == ProcessingStatus.Ready,
            cancellationToken);
        if (!ready) return Results.NotFound();
        var paragraphs = await db.Paragraphs.AsNoTracking().Where(x => x.BookId == bookId)
            .OrderBy(x => x.ReadingOrder).ToListAsync(cancellationToken);
        if (paragraphs.Count == 0) return Results.BadRequest(new { error = "The book has no readable extracted paragraphs." });
        return Results.Ok(ReadingSectionPlanner.Create(paragraphs));
    }

    private static async Task<IResult> RetryBook(Guid bookId, MarginDbContext db, ICurrentUser user, BookProcessingService processor, CancellationToken cancellationToken)
    {
        var book = await db.Books.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bookId && x.OwnerId == user.UserId, cancellationToken);
        if (book is null) return Results.NotFound();
        if (book.ProcessingStatus == ProcessingStatus.Processing && book.ProcessingStartedAt > DateTimeOffset.UtcNow.AddMinutes(-10))
            return Results.Conflict(new { error = "This book is already processing." });
        if (book.ProcessingStatus == ProcessingStatus.Processing)
            await db.Books.Where(x => x.Id == bookId).ExecuteUpdateAsync(x => x.SetProperty(b => b.ProcessingStatus, ProcessingStatus.Failed), cancellationToken);
        try { await processor.ProcessAsync(bookId, user.UserId, cancellationToken); }
        catch (Exception exception) when (exception is PdfValidationException or ScannedPdfException) { return Results.UnprocessableEntity(new { error = exception.Message }); }
        return Results.Ok(await BookQueries.DetailAsync(db, bookId, user.UserId, cancellationToken));
    }

    private static async Task<IResult> GetPdf(Guid bookId, MarginDbContext db, ICurrentUser user, IDocumentStorage storage, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var book = await db.Books.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bookId && x.OwnerId == user.UserId, cancellationToken);
        if (book is null) return Results.NotFound();
        var rangeText = httpContext.Request.Headers.Range.ToString();
        RangeHeaderValue? range = null;
        if (!string.IsNullOrWhiteSpace(rangeText))
        {
            if (!RangeHeaderValue.TryParse(rangeText, out range)
                || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
                || range.Ranges.Count != 1)
                return Results.BadRequest(new { error = "Request one valid PDF byte range at a time." });
            var item = range.Ranges.Single();
            if ((!item.From.HasValue && !item.To.HasValue) || (item.From.HasValue && item.To.HasValue && item.To < item.From))
                return Results.BadRequest(new { error = "The PDF byte range is not valid." });
        }
        var localPath = storage.GetLocalPath(book.StorageKey);
        if (localPath is not null) return Results.File(localPath, "application/pdf", enableRangeProcessing: true);
        try
        {
            return new PrivatePdfResult(await storage.OpenReadResponseAsync(book.StorageKey, range, cancellationToken));
        }
        catch (DocumentStorageReadException exception)
        {
            return Results.Problem(
                title: exception.IsTransient ? "The private PDF source is temporarily unavailable." : "The private PDF source could not be read.",
                statusCode: exception.IsTransient ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status502BadGateway);
        }
    }

    private static async Task<IResult> ReplaceChapters(Guid bookId, ReplaceChaptersRequest request, MarginDbContext db, ICurrentUser user, ChapterContentsService contents, CancellationToken cancellationToken)
    {
        var bookExists = await db.Books.AnyAsync(x => x.Id == bookId && x.OwnerId == user.UserId && x.ProcessingStatus == ProcessingStatus.Ready, cancellationToken);
        if (!bookExists) return Results.NotFound();
        var paragraphs = await db.Paragraphs.Where(x => x.BookId == bookId).OrderBy(x => x.ReadingOrder).ToListAsync(cancellationToken);
        var origin = request.Origin ?? ContentsOrigin.Detected;
        try { await contents.ReplaceAsync(bookId, paragraphs, request.Boundaries, origin, cancellationToken); }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
        return Results.Ok(await BookQueries.DetailAsync(db, bookId, user.UserId, cancellationToken));
    }

    private static async Task<IResult> UseContinuousReading(
        Guid bookId,
        MarginDbContext db,
        ICurrentUser user,
        ChapterContentsService contents,
        CancellationToken cancellationToken)
    {
        var result = await contents.UseContinuousReadingAsync(bookId, user.UserId, cancellationToken);
        return result switch
        {
            ContinuousReadingResult.NotFound => Results.NotFound(),
            ContinuousReadingResult.NotReady => Results.Conflict(new { error = "Only a ready book can use continuous reading." }),
            ContinuousReadingResult.NoParagraphs => Results.BadRequest(new { error = "The book has no extracted paragraphs." }),
            _ => Results.Ok(await BookQueries.DetailAsync(db, bookId, user.UserId, cancellationToken))
        };
    }

    private static async Task<IResult> GetReader(Guid bookId, Guid chapterId, MarginDbContext db, ICurrentUser user, CancellationToken cancellationToken)
    {
        var book = await db.Books.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bookId && x.OwnerId == user.UserId, cancellationToken);
        if (book is null) return Results.NotFound();
        var chapter = await db.Chapters.AsNoTracking().SingleOrDefaultAsync(x => x.Id == chapterId && x.BookId == bookId, cancellationToken);
        if (chapter is null) return Results.NotFound();
        if (book.ContentsOrigin != ContentsOrigin.Continuous && ChapterProgression.RequiresReview(chapter))
        {
            var learning = (await db.Chapters.AsNoTracking().Where(x => x.BookId == bookId).OrderBy(x => x.Order).ToListAsync(cancellationToken))
                .Where(ChapterProgression.RequiresReview).ToList();
            var index = learning.FindIndex(x => x.Id == chapter.Id);
            if (index > 0)
            {
                var previous = learning[index - 1];
                var unlocked = await db.ChapterReviews.AnyAsync(x => x.OwnerId == user.UserId && x.BookId == bookId && x.ChapterSnapshotId == previous.Id
                    && (x.Status == ChapterReviewStatus.Completed || (x.Status == ChapterReviewStatus.NeedsRevisit && x.ProgressionGranted)), cancellationToken);
                if (!unlocked) return Results.Json(new
                {
                    code = "chapter_locked",
                    error = "Complete the previous learning chapter review before opening this chapter.",
                    requiredChapterId = previous.Id,
                    requiredChapterTitle = previous.Title
                }, statusCode: StatusCodes.Status423Locked);
            }
        }
        var paragraphs = await db.Paragraphs.AsNoTracking().Where(x => x.BookId == bookId && x.ReadingOrder >= chapter.StartReadingOrder && x.ReadingOrder <= chapter.EndReadingOrder).OrderBy(x => x.ReadingOrder).ToListAsync(cancellationToken);
        var position = await db.ReadingPositions.AsNoTracking().SingleOrDefaultAsync(x => x.BookId == bookId && x.OwnerId == user.UserId, cancellationToken);
        var positionParagraph = position is null ? null : await db.Paragraphs.AsNoTracking().SingleOrDefaultAsync(x => x.BookId == bookId && x.Id == position.ParagraphId, cancellationToken);
        return Results.Ok(new ReaderDto(book.Id, book.Title, BookQueries.MapChapter(chapter, paragraphs),
            paragraphs.Select(x => new ParagraphDto(x.Id, x.ReadingOrder, x.PageNumber, x.PageParagraphIndex, x.Text)).ToList(),
            positionParagraph is null || position!.TextOffset < 0 || position.TextOffset > positionParagraph.Text.Length
                ? null
                : new ReadingPositionDto(position.ParagraphId, positionParagraph.ReadingOrder, position.TextOffset, position.UpdatedAt)));
    }

    private static async Task<IResult> SavePosition(Guid bookId, SaveReadingPositionRequest request, MarginDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (request.TextOffset < 0) return Results.BadRequest(new { error = "Text offset cannot be negative." });
        var paragraph = await db.Paragraphs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.ParagraphId && x.BookId == bookId && x.Book.OwnerId == user.UserId, cancellationToken);
        if (paragraph is null || request.TextOffset > paragraph.Text.Length) return Results.BadRequest(new { error = "The reading position is not valid for this book." });
        var existing = await db.ReadingPositions.SingleOrDefaultAsync(x => x.BookId == bookId && x.OwnerId == user.UserId, cancellationToken);
        if (existing is not null && request.ExpectedUpdatedAt.HasValue && existing.UpdatedAt > request.ExpectedUpdatedAt.Value)
        {
            var currentParagraph = await db.Paragraphs.AsNoTracking().SingleAsync(x => x.Id == existing.ParagraphId && x.BookId == bookId, cancellationToken);
            return Results.Conflict(new { error = "Your reading position has changed since this view was loaded.", current = new ReadingPositionDto(existing.ParagraphId, currentParagraph.ReadingOrder, existing.TextOffset, existing.UpdatedAt) });
        }
        var updatedAt = clock.GetUtcNow();
        if (existing is null)
        {
            existing = new ReadingPosition { BookId = bookId, OwnerId = user.UserId, ParagraphId = request.ParagraphId, TextOffset = request.TextOffset, UpdatedAt = updatedAt };
            db.ReadingPositions.Add(existing);
        }
        else
        {
            existing.ParagraphId = request.ParagraphId; existing.TextOffset = request.TextOffset; existing.UpdatedAt = updatedAt;
        }
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new ReadingPositionDto(existing.ParagraphId, paragraph.ReadingOrder, existing.TextOffset, existing.UpdatedAt));
    }
}

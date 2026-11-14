using Margin.Api.Books;
using Margin.Api.Data;
using Margin.Api.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Margin.Api.Tests;

public sealed class ChapterContentsPersistenceTests
{
    [Fact]
    public async Task Continuous_reading_atomically_replaces_contents_and_preserves_source_and_position()
    {
        await using var database = await RelationalBookDatabase.CreateAsync(confirmedContents: true);
        var originalParagraphs = database.Paragraphs.Select(x => new
        {
            x.Id, x.ReadingOrder, x.PageNumber, x.PageParagraphIndex, x.Text
        }).ToArray();
        var originalBook = await database.Context.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var originalPosition = await database.Context.ReadingPositions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var service = new ChapterContentsService(database.Context);

        var result = await service.UseContinuousReadingAsync(
            database.BookId, database.OwnerId, TestContext.Current.CancellationToken);

        await using var fresh = database.CreateContext();
        var detail = await BookQueries.DetailAsync(fresh, database.BookId, database.OwnerId, TestContext.Current.CancellationToken);
        var savedBook = await fresh.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var savedParagraphs = await fresh.Paragraphs.AsNoTracking().OrderBy(x => x.ReadingOrder).Select(x => new
        {
            x.Id, x.ReadingOrder, x.PageNumber, x.PageParagraphIndex, x.Text
        }).ToArrayAsync(TestContext.Current.CancellationToken);
        var savedPosition = await fresh.ReadingPositions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ContinuousReadingResult.Success, result);
        Assert.NotNull(detail);
        Assert.False(detail.HasCustomReadingMap);
        Assert.Equal(ContentsOrigin.Continuous, detail.ContentsOrigin);
        var fallback = Assert.Single(detail.Chapters);
        Assert.Equal("Full book", fallback.Title);
        Assert.Equal(originalParagraphs[0].Id, fallback.StartParagraphId);
        Assert.Equal(originalParagraphs[0].ReadingOrder, fallback.StartReadingOrder);
        Assert.Equal(originalParagraphs[^1].ReadingOrder, fallback.EndReadingOrder);
        Assert.Equal(originalBook.StorageKey, savedBook.StorageKey);
        Assert.Equal(originalBook.OriginalFileName, savedBook.OriginalFileName);
        Assert.Equal(originalBook.FileSizeBytes, savedBook.FileSizeBytes);
        Assert.Equal(originalParagraphs, savedParagraphs);
        Assert.Equal(originalPosition.ParagraphId, savedPosition.ParagraphId);
        Assert.Equal(originalPosition.TextOffset, savedPosition.TextOffset);
        Assert.Equal(originalPosition.UpdatedAt, savedPosition.UpdatedAt);
    }

    [Fact]
    public async Task Continuous_reading_insertion_failure_rolls_back_chapters_and_confirmation_flag()
    {
        var failure = new FailChapterInsertInterceptor();
        await using var database = await RelationalBookDatabase.CreateAsync(failure, confirmedContents: true);
        failure.Enabled = true;
        var service = new ChapterContentsService(database.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UseContinuousReadingAsync(
            database.BookId, database.OwnerId, TestContext.Current.CancellationToken));

        await using var fresh = database.CreateContext(withInterceptor: false);
        var book = await fresh.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var chapters = await fresh.Chapters.AsNoTracking().OrderBy(x => x.Order).ToListAsync(TestContext.Current.CancellationToken);
        Assert.True(book.HasCustomReadingMap);
        Assert.Equal(new[] { "Saved opening", "Saved second section" }, chapters.Select(x => x.Title));
    }

    [Fact]
    public async Task Continuous_reading_wrong_owner_leaves_existing_contents_unchanged()
    {
        await using var database = await RelationalBookDatabase.CreateAsync(confirmedContents: true);
        var service = new ChapterContentsService(database.Context);

        var result = await service.UseContinuousReadingAsync(
            database.BookId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        await using var fresh = database.CreateContext();
        var book = await fresh.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var chapters = await fresh.Chapters.AsNoTracking().OrderBy(x => x.Order).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ContinuousReadingResult.NotFound, result);
        Assert.True(book.HasCustomReadingMap);
        Assert.Equal(new[] { "Saved opening", "Saved second section" }, chapters.Select(x => x.Title));
    }

    [Fact]
    public async Task Continuous_reading_rejects_not_ready_book_without_changes()
    {
        await using var database = await RelationalBookDatabase.CreateAsync(
            confirmedContents: true, status: ProcessingStatus.Processing);
        var service = new ChapterContentsService(database.Context);

        var result = await service.UseContinuousReadingAsync(
            database.BookId, database.OwnerId, TestContext.Current.CancellationToken);

        await using var fresh = database.CreateContext();
        var book = await fresh.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var chapters = await fresh.Chapters.AsNoTracking().OrderBy(x => x.Order).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ContinuousReadingResult.NotReady, result);
        Assert.True(book.HasCustomReadingMap);
        Assert.Equal(new[] { "Saved opening", "Saved second section" }, chapters.Select(x => x.Title));
    }

    [Fact]
    public async Task Continuous_reading_rejects_book_without_extracted_paragraphs()
    {
        await using var database = await RelationalBookDatabase.CreateAsync(confirmedContents: true);
        await database.Context.Paragraphs.Where(x => x.BookId == database.BookId)
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        var service = new ChapterContentsService(database.Context);

        var result = await service.UseContinuousReadingAsync(
            database.BookId, database.OwnerId, TestContext.Current.CancellationToken);

        await using var fresh = database.CreateContext();
        var book = await fresh.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var chapters = await fresh.Chapters.AsNoTracking().OrderBy(x => x.Order).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ContinuousReadingResult.NoParagraphs, result);
        Assert.True(book.HasCustomReadingMap);
        Assert.Equal(new[] { "Saved opening", "Saved second section" }, chapters.Select(x => x.Title));
    }

    [Fact]
    public async Task Confirmation_replaces_fallback_and_fresh_detail_query_returns_persisted_contents()
    {
        await using var database = await RelationalBookDatabase.CreateAsync();
        var originalParagraphIds = database.Paragraphs.Select(x => x.Id).ToArray();
        var originalPosition = await database.Context.ReadingPositions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var service = new ChapterContentsService(database.Context);

        await service.ReplaceAsync(database.BookId, database.Paragraphs,
            [
                new ChapterBoundaryRequest("Opening", database.Paragraphs[0].Id),
                new ChapterBoundaryRequest("Second idea", database.Paragraphs[2].Id)
            ], TestContext.Current.CancellationToken);

        await using var fresh = database.CreateContext();
        var detail = await BookQueries.DetailAsync(fresh, database.BookId, database.OwnerId, TestContext.Current.CancellationToken);
        var savedPosition = await fresh.ReadingPositions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var savedParagraphIds = await fresh.Paragraphs.AsNoTracking().OrderBy(x => x.ReadingOrder).Select(x => x.Id).ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(detail);
        Assert.True(detail.HasCustomReadingMap);
        Assert.Equal(new[] { "Opening", "Second idea" }, detail.Chapters.Select(x => x.Title));
        Assert.DoesNotContain(detail.Chapters, x => x.Title == "Full book");
        Assert.Equal(originalParagraphIds, savedParagraphIds);
        Assert.Equal(originalPosition.ParagraphId, savedPosition.ParagraphId);
        Assert.Equal(originalPosition.TextOffset, savedPosition.TextOffset);
    }

    [Fact]
    public async Task App_created_sections_persist_atomically_and_preserve_resume_and_paragraphs()
    {
        await using var database = await RelationalBookDatabase.CreateAsync(confirmedContents: true);
        var originalParagraphs = database.Paragraphs.Select(x => new { x.Id, x.ReadingOrder, x.PageNumber, x.PageParagraphIndex, x.Text }).ToArray();
        var paragraphIds = originalParagraphs.Select(x => x.Id).ToArray();
        var position = await database.Context.ReadingPositions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var service = new ChapterContentsService(database.Context);

        await service.ReplaceAsync(database.BookId, database.Paragraphs,
            [new("Reading section 1", paragraphIds[0]), new("Reading section 2", paragraphIds[2])],
            ContentsOrigin.AppCreated, TestContext.Current.CancellationToken);

        await using var fresh = database.CreateContext();
        var book = await fresh.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var savedParagraphs = await fresh.Paragraphs.OrderBy(x => x.ReadingOrder).Select(x => new { x.Id, x.ReadingOrder, x.PageNumber, x.PageParagraphIndex, x.Text }).ToArrayAsync(TestContext.Current.CancellationToken);
        var savedPosition = await fresh.ReadingPositions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.True(book.HasCustomReadingMap);
        Assert.Equal(ContentsOrigin.AppCreated, book.ContentsOrigin);
        Assert.Equal(originalParagraphs, savedParagraphs);
        Assert.Equal(position.ParagraphId, savedPosition.ParagraphId);
        Assert.Equal(position.TextOffset, savedPosition.TextOffset);
    }

    [Fact]
    public async Task Invalid_boundaries_leave_existing_contents_and_confirmation_state_intact()
    {
        await using var database = await RelationalBookDatabase.CreateAsync();
        var service = new ChapterContentsService(database.Context);

        await Assert.ThrowsAsync<ArgumentException>(() => service.ReplaceAsync(database.BookId, database.Paragraphs,
            [new ChapterBoundaryRequest("Not from this book", Guid.NewGuid())], TestContext.Current.CancellationToken));

        await using var fresh = database.CreateContext();
        var book = await fresh.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var chapters = await fresh.Chapters.AsNoTracking().OrderBy(x => x.Order).ToListAsync(TestContext.Current.CancellationToken);
        Assert.False(book.HasCustomReadingMap);
        Assert.Single(chapters);
        Assert.Equal("Full book", chapters[0].Title);
    }

    [Fact]
    public async Task Relational_insertion_failure_rolls_back_deletion_and_confirmation_state()
    {
        var failure = new FailChapterInsertInterceptor();
        await using var database = await RelationalBookDatabase.CreateAsync(failure);
        failure.Enabled = true;
        var service = new ChapterContentsService(database.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReplaceAsync(database.BookId, database.Paragraphs,
            [
                new ChapterBoundaryRequest("Opening", database.Paragraphs[0].Id),
                new ChapterBoundaryRequest("Second idea", database.Paragraphs[2].Id)
            ], ContentsOrigin.AppCreated, TestContext.Current.CancellationToken));

        await using var fresh = database.CreateContext(withInterceptor: false);
        var book = await fresh.Books.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        var chapters = await fresh.Chapters.AsNoTracking().OrderBy(x => x.Order).ToListAsync(TestContext.Current.CancellationToken);
        Assert.False(book.HasCustomReadingMap);
        Assert.Equal(ContentsOrigin.Unconfirmed, book.ContentsOrigin);
        var fallback = Assert.Single(chapters);
        Assert.Equal("Full book", fallback.Title);
        Assert.Equal(0, fallback.StartReadingOrder);
        Assert.Equal(3, fallback.EndReadingOrder);
    }

    private sealed class FailChapterInsertInterceptor : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context!.ChangeTracker.Entries<Chapter>().Any(x => x.State == EntityState.Added))
                throw new InvalidOperationException("Simulated chapter insertion failure.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class RelationalBookDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        private readonly FailChapterInsertInterceptor? interceptor;

        private RelationalBookDatabase(SqliteConnection connection, MarginDbContext context, FailChapterInsertInterceptor? interceptor,
            Guid ownerId, Guid bookId, IReadOnlyList<Paragraph> paragraphs)
        {
            this.connection = connection;
            this.interceptor = interceptor;
            Context = context;
            OwnerId = ownerId;
            BookId = bookId;
            Paragraphs = paragraphs;
        }

        public MarginDbContext Context { get; }
        public Guid OwnerId { get; }
        public Guid BookId { get; }
        public IReadOnlyList<Paragraph> Paragraphs { get; }

        public static async Task<RelationalBookDatabase> CreateAsync(
            FailChapterInsertInterceptor? interceptor = null,
            bool confirmedContents = false,
            ProcessingStatus status = ProcessingStatus.Ready)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var options = Options(connection, interceptor);
            var context = new MarginDbContext(options);
            await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var ownerId = Guid.NewGuid();
            var bookId = Guid.NewGuid();
            var paragraphs = Enumerable.Range(0, 4).Select(order => new Paragraph
            {
                Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = order, PageNumber = order + 1,
                PageParagraphIndex = 0, Text = $"Paragraph {order} has stable source text."
            }).ToList();
            context.Books.Add(new Book
            {
                Id = bookId, OwnerId = ownerId, Title = "Synthetic book", OriginalFileName = "synthetic.pdf",
                StorageKey = "synthetic.pdf", FileSizeBytes = 12345, PageCount = 4,
                ProcessingStatus = status, HasCustomReadingMap = confirmedContents,
                ContentsOrigin = confirmedContents ? ContentsOrigin.Detected : ContentsOrigin.Unconfirmed
            });
            context.Paragraphs.AddRange(paragraphs);
            if (confirmedContents)
            {
                context.Chapters.AddRange(
                    new Chapter
                    {
                        Id = BookProcessingService.ChapterId(bookId, paragraphs[0].Id), BookId = bookId, Order = 0,
                        Title = "Saved opening", Kind = ReadingSectionKind.Chapter, StartParagraphId = paragraphs[0].Id,
                        StartReadingOrder = 0, EndReadingOrder = 1
                    },
                    new Chapter
                    {
                        Id = BookProcessingService.ChapterId(bookId, paragraphs[2].Id), BookId = bookId, Order = 1,
                        Title = "Saved second section", Kind = ReadingSectionKind.Chapter, StartParagraphId = paragraphs[2].Id,
                        StartReadingOrder = 2, EndReadingOrder = 3
                    });
            }
            else
            {
                context.Chapters.Add(new Chapter
                {
                    Id = BookProcessingService.ChapterId(bookId, paragraphs[0].Id), BookId = bookId, Order = 0,
                    Title = "Full book", Kind = ReadingSectionKind.Chapter, StartParagraphId = paragraphs[0].Id,
                    StartReadingOrder = 0, EndReadingOrder = 3
                });
            }
            context.ReadingPositions.Add(new ReadingPosition
            {
                BookId = bookId, OwnerId = ownerId, ParagraphId = paragraphs[1].Id, TextOffset = 5,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            context.ChangeTracker.Clear();
            return new RelationalBookDatabase(connection, context, interceptor, ownerId, bookId, paragraphs);
        }

        public MarginDbContext CreateContext(bool withInterceptor = true) =>
            new(Options(connection, withInterceptor ? interceptor : null));

        private static DbContextOptions<MarginDbContext> Options(SqliteConnection connection, SaveChangesInterceptor? interceptor)
        {
            var builder = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection);
            if (interceptor is not null) builder.AddInterceptors(interceptor);
            return builder.Options;
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}

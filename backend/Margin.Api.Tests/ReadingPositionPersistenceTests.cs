using Margin.Api.Books;
using Margin.Api.Data;
using Margin.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Margin.Api.Tests;

public sealed class ReadingPositionPersistenceTests
{
    [Fact]
    public async Task Position_survives_a_new_database_context_by_paragraph_and_offset()
    {
        var databaseName = $"margin-position-{Guid.NewGuid()}";
        var options = new DbContextOptionsBuilder<MarginDbContext>().UseInMemoryDatabase(databaseName).Options;
        var ownerId = Guid.NewGuid(); var bookId = Guid.NewGuid(); var paragraphId = Guid.NewGuid();

        await using (var write = new MarginDbContext(options))
        {
            write.Books.Add(new Book { Id = bookId, OwnerId = ownerId, Title = "Test", OriginalFileName = "test.pdf", StorageKey = "test.pdf" });
            write.Paragraphs.Add(new Paragraph { Id = paragraphId, BookId = bookId, ReadingOrder = 0, PageNumber = 7, PageParagraphIndex = 0, Text = "A stable place in the text." });
            write.ReadingPositions.Add(new ReadingPosition { BookId = bookId, OwnerId = ownerId, ParagraphId = paragraphId, TextOffset = 9, UpdatedAt = DateTimeOffset.UtcNow });
            await write.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var read = new MarginDbContext(options);
        var saved = await read.ReadingPositions.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(paragraphId, saved.ParagraphId);
        Assert.Equal(9, saved.TextOffset);
    }

    [Fact]
    public async Task Book_detail_resolves_saved_position_to_stable_paragraph_and_current_reading_order()
    {
        var options = new DbContextOptionsBuilder<MarginDbContext>().UseInMemoryDatabase($"margin-resume-{Guid.NewGuid()}").Options;
        var ownerId = Guid.NewGuid(); var bookId = Guid.NewGuid(); var paragraphId = Guid.NewGuid();
        var updatedAt = new DateTimeOffset(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);
        await using (var write = new MarginDbContext(options))
        {
            write.Books.Add(new Book { Id = bookId, OwnerId = ownerId, Title = "Resume", OriginalFileName = "resume.pdf", StorageKey = "resume.pdf", ProcessingStatus = ProcessingStatus.Ready });
            write.Paragraphs.Add(new Paragraph { Id = paragraphId, BookId = bookId, ReadingOrder = 42, PageNumber = 9, PageParagraphIndex = 0, Text = "A stable paragraph for resuming." });
            write.Chapters.Add(new Chapter { Id = Guid.NewGuid(), BookId = bookId, Order = 0, Title = "Current section", StartParagraphId = paragraphId, StartReadingOrder = 42, EndReadingOrder = 42 });
            write.ReadingPositions.Add(new ReadingPosition { BookId = bookId, OwnerId = ownerId, ParagraphId = paragraphId, TextOffset = 11, UpdatedAt = updatedAt });
            await write.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var read = new MarginDbContext(options);
        var detail = await BookQueries.DetailAsync(read, bookId, ownerId, TestContext.Current.CancellationToken);

        Assert.NotNull(detail?.Position);
        Assert.Equal(paragraphId, detail.Position.ParagraphId);
        Assert.Equal(42, detail.Position.ReadingOrder);
        Assert.Equal(11, detail.Position.TextOffset);
        Assert.Equal(updatedAt, detail.Position.UpdatedAt);
    }

    [Fact]
    public async Task Book_detail_ignores_a_position_whose_paragraph_no_longer_exists()
    {
        var options = new DbContextOptionsBuilder<MarginDbContext>().UseInMemoryDatabase($"margin-invalid-resume-{Guid.NewGuid()}").Options;
        var ownerId = Guid.NewGuid(); var bookId = Guid.NewGuid(); var paragraphId = Guid.NewGuid();
        await using (var write = new MarginDbContext(options))
        {
            write.Books.Add(new Book { Id = bookId, OwnerId = ownerId, Title = "Resume", OriginalFileName = "resume.pdf", StorageKey = "resume.pdf", ProcessingStatus = ProcessingStatus.Ready });
            write.Paragraphs.Add(new Paragraph { Id = paragraphId, BookId = bookId, ReadingOrder = 0, PageNumber = 1, PageParagraphIndex = 0, Text = "Readable text." });
            write.Chapters.Add(new Chapter { Id = Guid.NewGuid(), BookId = bookId, Order = 0, Title = "Full book", StartParagraphId = paragraphId, StartReadingOrder = 0, EndReadingOrder = 0 });
            write.ReadingPositions.Add(new ReadingPosition { BookId = bookId, OwnerId = ownerId, ParagraphId = Guid.NewGuid(), TextOffset = 2, UpdatedAt = DateTimeOffset.UtcNow });
            await write.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var read = new MarginDbContext(options);
        var detail = await BookQueries.DetailAsync(read, bookId, ownerId, TestContext.Current.CancellationToken);

        Assert.NotNull(detail);
        Assert.Null(detail.Position);
    }
}

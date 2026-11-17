using System.Net.Http.Json;
using System.Text.Json;
using Margin.Api.Books;
using Margin.Api.Data;
using Margin.Api.Domain;
using Margin.Api.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Margin.Api.Tests;

public sealed class ChapterContentsEndpointTests
{
    [Fact]
    public async Task Continuous_reading_endpoint_returns_updated_unconfirmed_fallback()
    {
        using var factory = new ChapterApiFactory();
        var seeded = await factory.SeedAsync(customContents: true);
        using var client = factory.CreateClient();

        using var response = await client.PutAsync(
            $"/api/books/{seeded.BookId}/continuous-reading", null, TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = json.RootElement;
        var fallback = Assert.Single(root.GetProperty("chapters").EnumerateArray().ToList());
        Assert.False(root.GetProperty("hasCustomReadingMap").GetBoolean());
        Assert.Equal("Full book", fallback.GetProperty("title").GetString());
        Assert.Equal(seeded.ParagraphIds[0], fallback.GetProperty("startParagraphId").GetGuid());
        Assert.Equal(0, fallback.GetProperty("startReadingOrder").GetInt32());
        Assert.Equal(3, fallback.GetProperty("endReadingOrder").GetInt32());
    }

    [Fact]
    public async Task Continuous_reading_endpoint_hides_other_owners_book()
    {
        using var factory = new ChapterApiFactory();
        var seeded = await factory.SeedAsync(bookOwnerId: Guid.NewGuid(), customContents: true);
        using var client = factory.CreateClient();

        using var response = await client.PutAsync(
            $"/api/books/{seeded.BookId}/continuous-reading", null, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Continuous_reading_endpoint_rejects_not_ready_book()
    {
        using var factory = new ChapterApiFactory();
        var seeded = await factory.SeedAsync(status: ProcessingStatus.Processing, customContents: true);
        using var client = factory.CreateClient();

        using var response = await client.PutAsync(
            $"/api/books/{seeded.BookId}/continuous-reading", null, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Confirmed_contents_replace_fallback_and_survive_a_fresh_get()
    {
        using var factory = new ChapterApiFactory();
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();

        var put = await client.PutAsJsonAsync($"/api/books/{seeded.BookId}/chapters", new
        {
            boundaries = new[]
            {
                new { title = "Opening", startParagraphId = seeded.ParagraphIds[0], kind = "chapter", hierarchyLevel = 0 },
                new { title = "Second idea", startParagraphId = seeded.ParagraphIds[2], kind = "chapter", hierarchyLevel = 0 }
            }
        }, TestContext.Current.CancellationToken);
        put.EnsureSuccessStatusCode();

        using var response = await client.GetAsync($"/api/books/{seeded.BookId}", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = json.RootElement;
        var chapters = root.GetProperty("chapters").EnumerateArray().ToList();

        Assert.True(root.GetProperty("hasCustomReadingMap").GetBoolean());
        Assert.Equal(new[] { "Opening", "Second idea" }, chapters.Select(x => x.GetProperty("title").GetString()));
        Assert.DoesNotContain(chapters, x => x.GetProperty("title").GetString() == "Full book");
    }

    [Fact]
    public async Task Paragraph_location_resolves_a_legacy_local_position_without_returning_book_text()
    {
        using var factory = new ChapterApiFactory();
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            $"/api/books/{seeded.BookId}/paragraphs/{seeded.ParagraphIds[2]}/location", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(seeded.ParagraphIds[2], json.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(2, json.RootElement.GetProperty("readingOrder").GetInt32());
        Assert.Equal("Paragraph 2 has stable source text.".Length, json.RootElement.GetProperty("textLength").GetInt32());
        Assert.False(json.RootElement.TryGetProperty("text", out _));
    }

    [Fact]
    public async Task Paragraph_location_hides_other_owners_book()
    {
        using var factory = new ChapterApiFactory();
        var seeded = await factory.SeedAsync(bookOwnerId: Guid.NewGuid());
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            $"/api/books/{seeded.BookId}/paragraphs/{seeded.ParagraphIds[0]}/location", TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Introductory_and_structural_sections_do_not_lock_the_first_learning_chapter()
    {
        using var factory = new ChapterApiFactory();
        var seeded = await factory.SeedProgressionBookAsync();
        using var client = factory.CreateClient();

        using var startReading = await client.GetAsync(
            $"/api/books/{seeded.BookId}/chapters/{seeded.IntroductionId}/reader", TestContext.Current.CancellationToken);
        using var firstLearning = await client.GetAsync(
            $"/api/books/{seeded.BookId}/chapters/{seeded.FirstLearningId}/reader", TestContext.Current.CancellationToken);
        using var laterLearning = await client.GetAsync(
            $"/api/books/{seeded.BookId}/chapters/{seeded.LaterLearningId}/reader", TestContext.Current.CancellationToken);

        startReading.EnsureSuccessStatusCode();
        firstLearning.EnsureSuccessStatusCode();
        Assert.Equal(System.Net.HttpStatusCode.Locked, laterLearning.StatusCode);
        var locked = await laterLearning.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Contains("previous learning chapter review", locked.GetProperty("error").GetString());
        Assert.Equal("chapter_locked", locked.GetProperty("code").GetString());
        Assert.Equal(seeded.FirstLearningId, locked.GetProperty("requiredChapterId").GetGuid());
        Assert.False(string.IsNullOrWhiteSpace(locked.GetProperty("requiredChapterTitle").GetString()));

        await factory.CompleteReviewAsync(seeded.BookId, seeded.FirstLearningId);
        using var unlockedLater = await client.GetAsync(
            $"/api/books/{seeded.BookId}/chapters/{seeded.LaterLearningId}/reader", TestContext.Current.CancellationToken);
        unlockedLater.EnsureSuccessStatusCode();
    }

    private sealed class ChapterApiFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection connection = new("Data Source=:memory:");
        private readonly Guid ownerId = Guid.NewGuid();

        public ChapterApiFactory() => connection.Open();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<MarginDbContext>>();
                services.RemoveAll<DbContextOptions>();
                services.RemoveAll<IDbContextOptionsConfiguration<MarginDbContext>>();
                services.RemoveAll<MarginDbContext>();
                services.AddDbContext<MarginDbContext>(options => options.UseSqlite(connection));
                services.RemoveAll<ICurrentUser>();
                services.AddSingleton<ICurrentUser>(new TestCurrentUser(ownerId));
            });
        }

        public async Task<(Guid BookId, Guid[] ParagraphIds)> SeedAsync(
            Guid? bookOwnerId = null,
            ProcessingStatus status = ProcessingStatus.Ready,
            bool customContents = false)
        {
            _ = CreateClient();
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var bookId = Guid.NewGuid();
            var paragraphs = Enumerable.Range(0, 4).Select(order => new Paragraph
            {
                Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = order, PageNumber = order + 1,
                PageParagraphIndex = 0, Text = $"Paragraph {order} has stable source text."
            }).ToList();
            db.Books.Add(new Book
            {
                Id = bookId, OwnerId = bookOwnerId ?? ownerId, Title = "Synthetic book", OriginalFileName = "synthetic.pdf",
                StorageKey = "synthetic.pdf", ProcessingStatus = status, HasCustomReadingMap = customContents
            });
            db.Paragraphs.AddRange(paragraphs);
            if (customContents)
            {
                db.Chapters.AddRange(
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
                db.Chapters.Add(new Chapter
                {
                    Id = BookProcessingService.ChapterId(bookId, paragraphs[0].Id), BookId = bookId, Order = 0,
                    Title = "Full book", Kind = ReadingSectionKind.Chapter, StartParagraphId = paragraphs[0].Id,
                    StartReadingOrder = 0, EndReadingOrder = 3
                });
            }
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            return (bookId, paragraphs.Select(x => x.Id).ToArray());
        }

        public async Task<ProgressionSeed> SeedProgressionBookAsync()
        {
            _ = CreateClient();
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var bookId = Guid.NewGuid();
            var paragraphs = Enumerable.Range(0, 5).Select(order => new Paragraph
            {
                Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = order, PageNumber = order + 1,
                PageParagraphIndex = 0, Text = $"Fresh fixture paragraph {order}."
            }).ToArray();
            var openingId = Guid.NewGuid();
            var introductionId = Guid.NewGuid();
            var partId = Guid.NewGuid();
            var firstLearningId = Guid.NewGuid();
            var laterLearningId = Guid.NewGuid();
            db.Books.Add(new Book
            {
                Id = bookId, OwnerId = ownerId, Title = "Fresh progression fixture", OriginalFileName = "fresh.pdf",
                StorageKey = "fresh.pdf", ProcessingStatus = ProcessingStatus.Ready, HasCustomReadingMap = true,
                ContentsOrigin = ContentsOrigin.Detected
            });
            db.Paragraphs.AddRange(paragraphs);
            db.Chapters.AddRange(
                Section(openingId, 0, "Opening pages", ReadingSectionKind.FrontMatter, true),
                // Reproduce an ambiguous introduction persisted as a Chapter by an earlier contents choice.
                Section(introductionId, 1, "Introduction: An opening idea", ReadingSectionKind.Chapter, false),
                Section(partId, 2, "Part One", ReadingSectionKind.Part, false),
                Section(firstLearningId, 3, "First learning chapter", ReadingSectionKind.Chapter, false),
                Section(laterLearningId, 4, "Later learning chapter", ReadingSectionKind.Chapter, false));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            return new(bookId, introductionId, firstLearningId, laterLearningId);

            Chapter Section(Guid id, int order, string title, ReadingSectionKind kind, bool frontMatter) => new()
            {
                Id = id, BookId = bookId, Order = order, Title = title, Kind = kind, IsFrontMatter = frontMatter,
                StartParagraphId = paragraphs[order].Id, StartReadingOrder = order, EndReadingOrder = order
            };
        }

        public async Task CompleteReviewAsync(Guid bookId, Guid chapterId)
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            var chapter = await db.Chapters.SingleAsync(x => x.Id == chapterId, TestContext.Current.CancellationToken);
            var paragraph = await db.Paragraphs.SingleAsync(x => x.BookId == bookId && x.ReadingOrder == chapter.StartReadingOrder, TestContext.Current.CancellationToken);
            var now = DateTimeOffset.UtcNow;
            db.ChapterReviews.Add(new ChapterReview
            {
                Id = Guid.NewGuid(), OwnerId = ownerId, BookId = bookId, ChapterSnapshotId = chapterId,
                StartParagraphId = paragraph.Id, EndParagraphId = paragraph.Id, SectionTitle = chapter.Title,
                StartReadingOrder = chapter.StartReadingOrder, EndReadingOrder = chapter.EndReadingOrder,
                ContentFingerprint = Guid.NewGuid().ToString("N"), Status = ChapterReviewStatus.Completed,
                GenerationStatus = ChapterReviewGenerationStatus.Ready, SummaryPrompt = "Summary", SummaryGuide = "Guide",
                CreatedAt = now, UpdatedAt = now
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) connection.Dispose();
        }
    }

    private sealed record ProgressionSeed(Guid BookId, Guid IntroductionId, Guid FirstLearningId, Guid LaterLearningId);

    private sealed record TestCurrentUser(Guid UserId) : ICurrentUser;
}

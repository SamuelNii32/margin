using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Margin.Api.Ai;
using Margin.Api.Data;
using Margin.Api.Domain;
using Margin.Api.Identity;
using Margin.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Margin.Api.Tests;

public sealed class AccountIsolationEndpointTests
{
    [Fact]
    public async Task Two_allowed_accounts_keep_libraries_nested_resources_pdfs_and_mutations_private()
    {
        using var factory = new IsolationFactory();
        var fixture = await factory.SeedAsync();
        using var owner = factory.ClientFor(fixture.Owner.UserId);
        using var friend = factory.ClientFor(fixture.Friend.UserId);
        using var invited = factory.ClientFor(fixture.InvitedUserId);

        using var ownerLibraryResponse = await owner.GetAsync("/api/books/", TestContext.Current.CancellationToken);
        using var friendLibraryResponse = await friend.GetAsync("/api/books/", TestContext.Current.CancellationToken);
        Assert.True(ownerLibraryResponse.IsSuccessStatusCode, await ownerLibraryResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(friendLibraryResponse.IsSuccessStatusCode, await friendLibraryResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var ownerLibrary = await ownerLibraryResponse.Content.ReadFromJsonAsync<JsonElement[]>(cancellationToken: TestContext.Current.CancellationToken);
        var friendLibrary = await friendLibraryResponse.Content.ReadFromJsonAsync<JsonElement[]>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal([fixture.Owner.BookId], ownerLibrary!.Select(x => x.GetProperty("id").GetGuid()));
        Assert.Equal([fixture.Friend.BookId], friendLibrary!.Select(x => x.GetProperty("id").GetGuid()));

        using var invitedLibraryResponse = await invited.GetAsync("/api/books/", TestContext.Current.CancellationToken);
        Assert.True(invitedLibraryResponse.IsSuccessStatusCode, await invitedLibraryResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var invitedLibrary = await invitedLibraryResponse.Content.ReadFromJsonAsync<JsonElement[]>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(invitedLibrary!);
        Assert.Equal(HttpStatusCode.NotFound, (await invited.GetAsync($"/api/books/{fixture.Owner.BookId}", TestContext.Current.CancellationToken)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/books/{fixture.Friend.BookId}", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/books/{fixture.Friend.BookId}/paragraphs?page=1&pageSize=20", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/books/{fixture.Friend.BookId}/vocabulary-notes", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/books/{fixture.Friend.BookId}/vocabulary-practice/sessions/{fixture.Friend.SessionId}", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/books/{fixture.Friend.BookId}/chapters/{fixture.Friend.ChapterId}/review/{fixture.Friend.ReviewId}", TestContext.Current.CancellationToken)).StatusCode);

        using var ownedPdfRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/books/{fixture.Owner.BookId}/pdf");
        ownedPdfRequest.Headers.Range = new RangeHeaderValue(0, 7);
        using var ownedPdf = await owner.SendAsync(ownedPdfRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.PartialContent, ownedPdf.StatusCode);
        Assert.Equal(8, (await ownedPdf.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Length);
        using var foreignPdfRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/books/{fixture.Friend.BookId}/pdf");
        foreignPdfRequest.Headers.Range = new RangeHeaderValue(0, 7);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.SendAsync(foreignPdfRequest, TestContext.Current.CancellationToken)).StatusCode);

        using var position = await owner.PutAsJsonAsync($"/api/books/{fixture.Friend.BookId}/position",
            new { paragraphId = fixture.Friend.ParagraphId, textOffset = 1 }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, position.StatusCode);
        using var practiceMutation = await owner.PutAsJsonAsync(
            $"/api/books/{fixture.Friend.BookId}/vocabulary-practice/sessions/{fixture.Friend.SessionId}/items/{fixture.Friend.ItemId}/recognition",
            new { answer = "private", notSure = false, submissionId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, practiceMutation.StatusCode);
        using var reviewMutation = await owner.PutAsJsonAsync(
            $"/api/books/{fixture.Friend.BookId}/chapters/{fixture.Friend.ChapterId}/review/{fixture.Friend.ReviewId}/questions/{fixture.Friend.QuestionId}/draft",
            new { text = "must not be saved" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, reviewMutation.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(
            $"/api/books/{fixture.Owner.BookId}/chapters/{fixture.Owner.ChapterId}/review/{fixture.Owner.ReviewId}", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await friend.GetAsync(
            $"/api/books/{fixture.Friend.BookId}/chapters/{fixture.Friend.ChapterId}/review/{fixture.Friend.ReviewId}", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal("friend draft", await factory.QuestionDraftAsync(fixture.Friend.QuestionId));
    }

    private sealed class IsolationFactory : WebApplicationFactory<Program>
    {
        private readonly string databaseName = $"margin-account-isolation-{Guid.NewGuid():N}";
        private readonly FixtureStorage storage = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<MarginDbContext>>();
                services.RemoveAll<DbContextOptions>();
                services.RemoveAll<IDbContextOptionsConfiguration<MarginDbContext>>();
                services.RemoveAll<MarginDbContext>();
                services.AddDbContext<MarginDbContext>(options => options.UseInMemoryDatabase(databaseName));
                services.RemoveAll<ICurrentUser>();
                services.AddScoped<ICurrentUser, HeaderCurrentUser>();
                services.RemoveAll<IDocumentStorage>();
                services.AddSingleton<IDocumentStorage>(storage);
                services.RemoveAll<IAiClient>();
                services.AddSingleton<IAiClient, DeterministicTestAiClient>();
            });
        }

        public HttpClient ClientFor(Guid userId)
        {
            var client = CreateClient();
            client.DefaultRequestHeaders.Add("X-Margin-Test-User", userId.ToString());
            return client;
        }

        public async Task<IsolationFixture> SeedAsync()
        {
            _ = CreateClient();
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var owner = AddAccount(db, "owner", "owner draft");
            var friend = AddAccount(db, "friend", "friend draft");
            var invitedUserId = Guid.NewGuid();
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            storage.Add(owner.StorageKey); storage.Add(friend.StorageKey);
            return new(owner, friend, invitedUserId);
        }

        public async Task<string?> QuestionDraftAsync(Guid questionId)
        {
            await using var scope = Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<MarginDbContext>().ChapterReviewQuestions
                .Where(x => x.Id == questionId).Select(x => x.DraftAnswer).SingleAsync(TestContext.Current.CancellationToken);
        }

        private static AccountFixture AddAccount(MarginDbContext db, string label, string draft)
        {
            var userId = Guid.NewGuid(); var bookId = Guid.NewGuid(); var paragraphId = Guid.NewGuid(); var chapterId = Guid.NewGuid();
            var noteId = Guid.NewGuid(); var sessionId = Guid.NewGuid(); var itemId = Guid.NewGuid(); var reviewId = Guid.NewGuid(); var questionId = Guid.NewGuid();
            var storageKey = $"{userId:N}/{bookId:N}.pdf"; var now = DateTimeOffset.UtcNow;
            db.Books.Add(new Book { Id = bookId, OwnerId = userId, Title = $"{label} library", OriginalFileName = $"{label}.pdf",
                StorageKey = storageKey, FileSizeBytes = 64, PageCount = 1, ProcessingStatus = ProcessingStatus.Ready,
                HasCustomReadingMap = true, ContentsOrigin = ContentsOrigin.Manual, CreatedAt = now });
            db.Paragraphs.Add(new Paragraph { Id = paragraphId, BookId = bookId, ReadingOrder = 0, PageNumber = 1, PageParagraphIndex = 0,
                Text = $"Private source text for {label}." });
            db.Chapters.Add(new Chapter { Id = chapterId, BookId = bookId, Order = 0, Title = "Private chapter", Kind = ReadingSectionKind.Chapter,
                StartParagraphId = paragraphId, StartReadingOrder = 0, EndReadingOrder = 0 });
            db.VocabularyNotes.Add(new VocabularyNote { Id = noteId, OwnerId = userId, BookId = bookId, ParagraphId = paragraphId,
                StartOffset = 0, EndOffset = 7, SelectedText = "Private", NormalizedSelection = "private", SourceSentence = "Private source.",
                SourceContextHash = Guid.NewGuid().ToString("N"), SourcePage = 1, Status = VocabularyGenerationStatus.Ready,
                AttemptId = Guid.NewGuid(), LeaseExpiresAt = now, ContextualMeaning = "Not shared", PlainEnglishExplanation = "Private explanation.",
                ExampleOne = "Private example one.", ExampleTwo = "Private example two.", AttemptCount = 1, CreatedAt = now, UpdatedAt = now });
            db.VocabularyPracticeSessions.Add(new VocabularyPracticeSession { Id = sessionId, OwnerId = userId, BookId = bookId,
                ScopeTitle = "Whole book", Status = VocabularyPracticeStatus.Recognition, Mode = VocabularyPracticeSessionMode.Legacy,
                RequestedCount = 1, CreatedAt = now, UpdatedAt = now, Items = [new VocabularyPracticeItem { Id = itemId, SourceNoteId = noteId,
                    SourceParagraphId = paragraphId, Order = 0, SelectedText = "Private", NormalizedSelection = "private", ContextualMeaning = "Not shared",
                    SourceSentence = "Private source.", SourcePage = 1, QuestionSentence = "_____ source.", ChoicesJson = "[\"Private\",\"Other\"]" }] });
            db.ChapterReviews.Add(new ChapterReview { Id = reviewId, OwnerId = userId, BookId = bookId, ChapterSnapshotId = chapterId,
                StartParagraphId = paragraphId, EndParagraphId = paragraphId, SectionTitle = "Private chapter", StartReadingOrder = 0, EndReadingOrder = 0,
                ContentFingerprint = Guid.NewGuid().ToString("N"), Status = ChapterReviewStatus.InProgress, GenerationStatus = ChapterReviewGenerationStatus.Ready,
                SummaryPrompt = "Private summary", SummaryGuide = "Private guide", CreatedAt = now, UpdatedAt = now,
                Questions = [new ChapterReviewQuestion { Id = questionId, Order = 0, Prompt = "Private question", AnswerGuide = "Private guide",
                    SourceParagraphIdsJson = JsonSerializer.Serialize(new[] { paragraphId }), DraftAnswer = draft }] });
            return new(userId, bookId, paragraphId, chapterId, noteId, sessionId, itemId, reviewId, questionId, storageKey);
        }

    }

    private sealed class HeaderCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
    {
        public Guid UserId { get; } = Guid.TryParse(accessor.HttpContext?.Request.Headers["X-Margin-Test-User"].ToString(), out var id) && id != Guid.Empty
            ? id : throw new UnauthorizedAccessException("Missing isolated fixture account.");
    }

    private sealed class FixtureStorage : IDocumentStorage
    {
        private readonly HashSet<string> keys = [];
        public void Add(string key) => keys.Add(key);
        public Task<string> SaveAsync(Guid ownerId, Guid bookId, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string storageKey, CancellationToken cancellationToken) => Task.FromResult<Stream>(keys.Contains(storageKey)
            ? new MemoryStream(Enumerable.Range(0, 64).Select(x => (byte)x).ToArray(), writable: false)
            : throw new FileNotFoundException());
        public Task<DocumentReadResponse> OpenReadResponseAsync(string storageKey, RangeHeaderValue? range, CancellationToken cancellationToken)
        {
            if (!keys.Contains(storageKey)) throw new FileNotFoundException();
            var bytes = Enumerable.Range(0, 64).Select(x => (byte)x).ToArray();
            if (range is null) return Task.FromResult(new DocumentReadResponse(200, new MemoryStream(bytes, writable: false), bytes.Length, null, null, null, true));
            var item = range.Ranges.Single();
            var start = item.From ?? Math.Max(0, bytes.Length - item.To!.Value);
            var end = item.From.HasValue ? Math.Min(item.To ?? bytes.Length - 1, bytes.Length - 1) : bytes.Length - 1;
            if (start >= bytes.Length)
                return Task.FromResult(new DocumentReadResponse(416, Stream.Null, 0, $"bytes */{bytes.Length}", null, null, true));
            var selected = bytes[(int)start..((int)end + 1)];
            return Task.FromResult(new DocumentReadResponse(206, new MemoryStream(selected, writable: false), selected.Length,
                $"bytes {start}-{end}/{bytes.Length}", null, null, true));
        }
        public Task DeleteIfExistsAsync(string storageKey, CancellationToken cancellationToken) { keys.Remove(storageKey); return Task.CompletedTask; }
        public string? GetLocalPath(string storageKey) => null;
    }

    private sealed record IsolationFixture(AccountFixture Owner, AccountFixture Friend, Guid InvitedUserId);
    private sealed record AccountFixture(Guid UserId, Guid BookId, Guid ParagraphId, Guid ChapterId, Guid NoteId, Guid SessionId,
        Guid ItemId, Guid ReviewId, Guid QuestionId, string StorageKey);
}

using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Margin.Api.Ai;
using Margin.Api.Data;
using Margin.Api.Domain;
using Margin.Api.Identity;
using Margin.Api.Vocabulary;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Margin.Api.Tests;

public sealed class VocabularyEndpointTests
{
    [Fact]
    public async Task Explanation_is_saved_and_exact_repeat_is_cached_without_generation()
    {
        using var factory = new VocabularyFactory();
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();

        var first = await Explain(client, seeded);
        var second = await Explain(client, seeded);

        Assert.Equal("saved", first.GetProperty("state").GetString());
        Assert.False(first.GetProperty("cacheHit").GetBoolean());
        Assert.Equal("saved", second.GetProperty("state").GetString());
        Assert.True(second.GetProperty("cacheHit").GetBoolean());
        Assert.Equal(1, factory.Ai.Calls);
        Assert.Equal(2, first.GetProperty("note").GetProperty("sourcePage").GetInt32());
    }

    [Fact]
    public async Task Unconfigured_provider_rejects_new_generation_but_still_serves_an_existing_cache_entry()
    {
        using var factory = new VocabularyFactory { UseUnconfiguredAi = true };
        var uncached = await factory.SeedAsync();
        var cached = await factory.SeedAsync();
        await factory.SeedReadyAsync(cached);
        using var client = factory.CreateClient();

        using var unavailable = await client.PostAsJsonAsync($"/api/books/{uncached.BookId}/vocabulary-explanations", new
        { paragraphId = uncached.TargetParagraphId, startOffset = uncached.Start, endOffset = uncached.End, selectedText = uncached.Selected }, TestContext.Current.CancellationToken);
        var unavailableBody = await unavailable.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var reused = await Explain(client, cached);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal("ai_not_configured", unavailableBody.GetProperty("code").GetString());
        Assert.Contains(uncached.Selected, unavailableBody.GetProperty("originalSentence").GetString());
        Assert.Equal(2, unavailableBody.GetProperty("sourcePage").GetInt32());
        Assert.Equal(0, await factory.VocabularyCountAsync(uncached.BookId));
        Assert.Equal("saved", reused.GetProperty("state").GetString());
        Assert.True(reused.GetProperty("cacheHit").GetBoolean());
        Assert.Equal("cached meaning", reused.GetProperty("note").GetProperty("contextualMeaning").GetString());
    }

    [Fact]
    public async Task Insufficient_context_is_reported_honestly_and_never_listed_as_a_saved_note()
    {
        using var factory = new VocabularyFactory { Ai = { Response = "{\"status\":\"insufficientContext\",\"contextualMeaning\":null,\"plainEnglishExplanation\":null,\"examples\":[],\"reason\":\"The stored context is incomplete.\"}" } };
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();

        var result = await Explain(client, seeded);
        var notes = await client.GetFromJsonAsync<JsonElement>($"/api/books/{seeded.BookId}/vocabulary-notes", TestContext.Current.CancellationToken);

        Assert.Equal("failed", result.GetProperty("state").GetString());
        Assert.Equal("insufficient_context", result.GetProperty("errorCode").GetString());
        Assert.Empty(notes.EnumerateArray());
    }

    [Fact]
    public async Task Foreign_book_paragraph_and_changed_substring_are_rejected()
    {
        using var factory = new VocabularyFactory();
        var owned = await factory.SeedAsync();
        var foreign = await factory.SeedAsync(ownerId: Guid.NewGuid());
        using var client = factory.CreateClient();

        var crossBook = await client.PostAsJsonAsync($"/api/books/{owned.BookId}/vocabulary-explanations", new
        { paragraphId = foreign.TargetParagraphId, startOffset = foreign.Start, endOffset = foreign.End, selectedText = foreign.Selected }, TestContext.Current.CancellationToken);
        var changed = await client.PostAsJsonAsync($"/api/books/{owned.BookId}/vocabulary-explanations", new
        { paragraphId = owned.TargetParagraphId, startOffset = owned.Start, endOffset = owned.End, selectedText = "different" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, crossBook.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
        Assert.Equal(0, factory.Ai.Calls);
    }

    [Fact]
    public async Task Foreign_owned_book_is_not_disclosed()
    {
        using var factory = new VocabularyFactory();
        var foreign = await factory.SeedAsync(ownerId: Guid.NewGuid());
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync($"/api/books/{foreign.BookId}/vocabulary-explanations", new
        { paragraphId = foreign.TargetParagraphId, startOffset = foreign.Start, endOffset = foreign.End, selectedText = foreign.Selected }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, factory.Ai.Calls);
    }

    [Fact]
    public async Task Malformed_output_is_not_saved_and_retry_is_explicit()
    {
        using var factory = new VocabularyFactory { Ai = { Response = "not-json" } };
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();

        var result = await Explain(client, seeded);
        using var notes = await client.GetAsync($"/api/books/{seeded.BookId}/vocabulary-notes", TestContext.Current.CancellationToken);
        notes.EnsureSuccessStatusCode();
        var listed = await notes.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("failed", result.GetProperty("state").GetString());
        Assert.Equal("ai_malformed_output", result.GetProperty("errorCode").GetString());
        Assert.Empty(listed.EnumerateArray());
        Assert.Equal(1, factory.Ai.Calls);
    }

    [Fact]
    public async Task Active_reservation_returns_pending_and_status_check_never_generates()
    {
        using var factory = new VocabularyFactory();
        var seeded = await factory.SeedAsync();
        var lookupId = await factory.SeedGeneratingAsync(seeded, DateTimeOffset.UtcNow.AddMinutes(2));
        using var client = factory.CreateClient();

        var duplicate = await Explain(client, seeded);
        using var statusResponse = await client.GetAsync($"/api/books/{seeded.BookId}/vocabulary-explanations/{lookupId}", TestContext.Current.CancellationToken);
        var status = await statusResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("pending", duplicate.GetProperty("state").GetString());
        Assert.Equal("pending", status.GetProperty("state").GetString());
        Assert.Equal(0, factory.Ai.Calls);
    }

    [Fact]
    public async Task Concurrent_duplicate_request_observes_one_atomic_reservation_and_one_generation()
    {
        using var factory = new VocabularyFactory();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Ai.Handler = async cancellationToken => { await gate.Task.WaitAsync(cancellationToken); return factory.Ai.Response; };
        var seeded = await factory.SeedAsync();
        using var firstClient = factory.CreateClient();
        using var secondClient = factory.CreateClient();

        var firstRequest = Explain(firstClient, seeded);
        await factory.WaitForReservationAsync(seeded.BookId);
        var duplicate = await Explain(secondClient, seeded);
        Assert.Equal("pending", duplicate.GetProperty("state").GetString());
        Assert.Equal(1, factory.Ai.Calls);

        gate.SetResult();
        var completed = await firstRequest;
        Assert.Equal("saved", completed.GetProperty("state").GetString());
        Assert.Equal(1, factory.Ai.Calls);
    }

    [Fact]
    public async Task Expired_attempt_does_not_restart_until_explicit_retry_and_old_attempt_cannot_win()
    {
        using var factory = new VocabularyFactory();
        var seeded = await factory.SeedAsync();
        var lookupId = await factory.SeedGeneratingAsync(seeded, DateTimeOffset.UtcNow.AddMinutes(-2));
        var oldAttempt = await factory.AttemptIdAsync(lookupId);
        using var client = factory.CreateClient();

        var duplicate = await Explain(client, seeded);
        Assert.Equal("generation_abandoned", duplicate.GetProperty("errorCode").GetString());
        Assert.Equal(0, factory.Ai.Calls);

        using var retryResponse = await client.PostAsync($"/api/books/{seeded.BookId}/vocabulary-explanations/{lookupId}/retry", null, TestContext.Current.CancellationToken);
        retryResponse.EnsureSuccessStatusCode();
        var retried = await retryResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
        var newAttempt = retried.GetProperty("attemptId").GetGuid();

        Assert.Equal("saved", retried.GetProperty("state").GetString());
        Assert.NotEqual(oldAttempt, newAttempt);
        Assert.Equal(1, factory.Ai.Calls);
        Assert.Equal(newAttempt, await factory.AttemptIdAsync(lookupId));
    }

    [Fact]
    public async Task Validated_result_save_failure_returns_signed_recovery_and_retry_save_does_not_call_ai()
    {
        var interceptor = new FailVocabularyUpdatesInterceptor(3);
        using var factory = new VocabularyFactory(interceptor);
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();

        var result = await Explain(client, seeded);
        Assert.Equal("couldntSave", result.GetProperty("state").GetString());
        Assert.Equal("enough available money", result.GetProperty("explanation").GetProperty("contextualMeaning").GetString());
        var token = result.GetProperty("recoveryToken").GetString();

        await Assert.ThrowsAsync<ArgumentException>(() => factory.RetrySaveAsAsync(Guid.NewGuid(), seeded.BookId, token!));
        using var retryResponse = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/vocabulary-explanations/retry-save",
            new { recoveryToken = token }, TestContext.Current.CancellationToken);
        var saved = await retryResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("saved", saved.GetProperty("state").GetString());
        Assert.Equal(1, factory.Ai.Calls);
    }

    [Fact]
    public async Task Notes_regroup_after_contents_replacement_and_can_be_removed()
    {
        using var factory = new VocabularyFactory();
        var seeded = await factory.SeedAsync();
        await factory.SeedPositionAsync(seeded, 4);
        using var client = factory.CreateClient();
        var saved = await Explain(client, seeded);
        var noteId = saved.GetProperty("note").GetProperty("id").GetGuid();

        using var replace = await client.PutAsJsonAsync($"/api/books/{seeded.BookId}/chapters", new
        {
            origin = "appCreated",
            boundaries = new[]
            {
                new { title = "Reading section 1", startParagraphId = seeded.ParagraphIds[0], kind = "chapter", hierarchyLevel = 0 },
                new { title = "Reading section 2", startParagraphId = seeded.ParagraphIds[1], kind = "chapter", hierarchyLevel = 0 }
            }
        }, TestContext.Current.CancellationToken);
        replace.EnsureSuccessStatusCode();

        var notes = await client.GetFromJsonAsync<JsonElement>($"/api/books/{seeded.BookId}/vocabulary-notes", TestContext.Current.CancellationToken);
        Assert.Equal("Reading section 2", notes[0].GetProperty("sectionTitle").GetString());
        Assert.Equal("appCreated", notes[0].GetProperty("contentsOrigin").GetString());
        var position = await factory.PositionAsync(seeded.BookId);
        Assert.Equal(seeded.ParagraphIds[0], position.ParagraphId);
        Assert.Equal(4, position.TextOffset);

        using var removed = await client.DeleteAsync($"/api/books/{seeded.BookId}/vocabulary-notes/{noteId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        notes = await client.GetFromJsonAsync<JsonElement>($"/api/books/{seeded.BookId}/vocabulary-notes", TestContext.Current.CancellationToken);
        Assert.Empty(notes.EnumerateArray());
    }

    [Fact]
    public async Task Book_deletion_during_generation_prevents_late_result_from_recreating_data()
    {
        using var factory = new VocabularyFactory();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Ai.Handler = async cancellationToken => { await gate.Task.WaitAsync(cancellationToken); return factory.Ai.Response; };
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();

        var request = Explain(client, seeded);
        await factory.WaitForReservationAsync(seeded.BookId);
        await factory.DeleteBookAsync(seeded.BookId);
        gate.SetResult();
        var result = await request;

        Assert.Equal("generation_superseded", result.GetProperty("errorCode").GetString());
        Assert.Equal(0, await factory.VocabularyCountAsync(seeded.BookId));
    }

    private static async Task<JsonElement> Explain(HttpClient client, SeededBook seeded)
    {
        using var response = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/vocabulary-explanations", new
        { paragraphId = seeded.TargetParagraphId, startOffset = seeded.Start, endOffset = seeded.End, selectedText = seeded.Selected }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
    }

    private sealed class VocabularyFactory(DbCommandInterceptor? interceptor = null) : WebApplicationFactory<Program>
    {
        private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"margin-vocabulary-{Guid.NewGuid():N}.db");
        private readonly Guid ownerId = Guid.NewGuid();
        public ScriptedAiClient Ai { get; } = new();
        public bool UseUnconfiguredAi { get; init; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<MarginDbContext>>(); services.RemoveAll<DbContextOptions>();
                services.RemoveAll<IDbContextOptionsConfiguration<MarginDbContext>>(); services.RemoveAll<MarginDbContext>();
                services.AddDbContext<MarginDbContext>(options => { options.UseSqlite($"Data Source={databasePath}"); if (interceptor is not null) options.AddInterceptors(interceptor); });
                services.RemoveAll<ICurrentUser>(); services.AddSingleton<ICurrentUser>(new TestCurrentUser(ownerId));
                services.RemoveAll<IAiClient>();
                services.AddSingleton<IAiClient>(UseUnconfiguredAi ? new UnconfiguredAiClient() : Ai);
            });
        }

        public async Task<SeededBook> SeedAsync(Guid? ownerId = null)
        {
            _ = CreateClient();
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var bookId = Guid.NewGuid();
            var paragraphs = new[]
            {
                new Paragraph { Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = 0, PageNumber = 1, PageParagraphIndex = 0, Text = "Earlier context introduces the topic." },
                new Paragraph { Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = 1, PageNumber = 2, PageParagraphIndex = 0, Text = "Liquidity helps a firm meet its current obligations. A second sentence adds context." },
                new Paragraph { Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = 2, PageNumber = 3, PageParagraphIndex = 0, Text = "Later context closes the example." }
            };
            db.Books.Add(new Book { Id = bookId, OwnerId = ownerId ?? this.ownerId, Title = "Vocabulary fixture", OriginalFileName = "fixture.pdf", StorageKey = "fixture.pdf", ProcessingStatus = ProcessingStatus.Ready });
            db.Paragraphs.AddRange(paragraphs);
            db.Chapters.Add(new Chapter { Id = Guid.NewGuid(), BookId = bookId, Order = 0, Title = "Full book", Kind = ReadingSectionKind.Chapter, StartParagraphId = paragraphs[0].Id, StartReadingOrder = 0, EndReadingOrder = 2 });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            var start = paragraphs[1].Text.IndexOf("Liquidity", StringComparison.Ordinal);
            return new SeededBook(bookId, paragraphs.Select(x => x.Id).ToArray(), paragraphs[1].Id, start, start + 9, "Liquidity");
        }

        public async Task<Guid> SeedGeneratingAsync(SeededBook book, DateTimeOffset lease)
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            var paragraphs = await db.Paragraphs.Where(x => x.BookId == book.BookId).OrderBy(x => x.ReadingOrder).ToListAsync();
            var source = Margin.Api.Vocabulary.VocabularySourceContext.Create(paragraphs, book.TargetParagraphId, book.Start, book.End, book.Selected);
            var note = new VocabularyNote { Id = Guid.NewGuid(), OwnerId = ownerId, BookId = book.BookId, ParagraphId = book.TargetParagraphId,
                StartOffset = book.Start, EndOffset = book.End, SelectedText = book.Selected, NormalizedSelection = "liquidity", SourceSentence = source.OriginalSentence,
                SourceContextHash = source.ContextHash, SourcePage = 2, Status = VocabularyGenerationStatus.Generating, AttemptId = Guid.NewGuid(), LeaseExpiresAt = lease,
                AttemptCount = 1, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            db.VocabularyNotes.Add(note); await db.SaveChangesAsync(); return note.Id;
        }

        public async Task SeedReadyAsync(SeededBook book)
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            var paragraphs = await db.Paragraphs.Where(x => x.BookId == book.BookId).OrderBy(x => x.ReadingOrder).ToListAsync();
            var source = Margin.Api.Vocabulary.VocabularySourceContext.Create(paragraphs, book.TargetParagraphId, book.Start, book.End, book.Selected);
            db.VocabularyNotes.Add(new VocabularyNote { Id = Guid.NewGuid(), OwnerId = ownerId, BookId = book.BookId, ParagraphId = book.TargetParagraphId,
                StartOffset = book.Start, EndOffset = book.End, SelectedText = book.Selected, NormalizedSelection = "liquidity", SourceSentence = source.OriginalSentence,
                SourceContextHash = source.ContextHash, SourcePage = 2, Status = VocabularyGenerationStatus.Ready, AttemptId = Guid.NewGuid(), LeaseExpiresAt = DateTimeOffset.UtcNow,
                ContextualMeaning = "cached meaning", PlainEnglishExplanation = "cached explanation", ExampleOne = "First cached example.", ExampleTwo = "Second cached example.",
                AttemptCount = 1, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        public async Task SeedPositionAsync(SeededBook book, int offset)
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            db.ReadingPositions.Add(new ReadingPosition { BookId = book.BookId, OwnerId = ownerId, ParagraphId = book.ParagraphIds[0], TextOffset = offset, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        public async Task<ReadingPosition> PositionAsync(Guid bookId)
        {
            await using var scope = Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<MarginDbContext>().ReadingPositions.AsNoTracking().SingleAsync(x => x.BookId == bookId && x.OwnerId == ownerId);
        }

        public async Task<Guid> AttemptIdAsync(Guid id) { await using var scope = Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<MarginDbContext>().VocabularyNotes.Where(x => x.Id == id).Select(x => x.AttemptId).SingleAsync(); }
        public async Task<int> VocabularyCountAsync(Guid bookId) { await using var scope = Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<MarginDbContext>().VocabularyNotes.CountAsync(x => x.BookId == bookId); }
        public async Task RetrySaveAsAsync(Guid ownerId, Guid bookId, string token)
        {
            await using var scope = Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<VocabularyService>().RetrySaveAsync(ownerId, bookId, token, TestContext.Current.CancellationToken);
        }
        public async Task WaitForReservationAsync(Guid bookId) { for (var i = 0; i < 100; i++) { if (await VocabularyCountAsync(bookId) > 0) return; await Task.Delay(10); } throw new TimeoutException(); }
        public async Task DeleteBookAsync(Guid bookId) { await using var scope = Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<MarginDbContext>().Books.Where(x => x.Id == bookId).ExecuteDeleteAsync(); }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    public sealed class ScriptedAiClient : IAiClient
    {
        private int calls;
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test"; public int Calls => calls;
        public string Response { get; set; } = "{\"status\":\"explained\",\"contextualMeaning\":\"enough available money\",\"plainEnglishExplanation\":\"Here, the word describes money the firm can use to meet obligations that are due now.\",\"examples\":[\"The shop kept enough liquidity to pay its suppliers on time.\",\"Emergency savings gave the family liquidity during the delay.\"],\"reason\":null}";
        public Func<CancellationToken, Task<string>>? Handler { get; set; }
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken) { Interlocked.Increment(ref calls); return Handler is null ? Response : await Handler(cancellationToken); }
    }

    private sealed class FailVocabularyUpdatesInterceptor(int failures) : DbCommandInterceptor
    {
        private int remaining = failures;
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            if (remaining > 0 && command.CommandText.StartsWith("UPDATE \"VocabularyNotes\"", StringComparison.OrdinalIgnoreCase))
            { remaining--; throw new DbExceptionForTest(); }
            return result;
        }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            new(NonQueryExecuting(command, eventData, result));
    }
    private sealed class DbExceptionForTest : DbException;
    private sealed record TestCurrentUser(Guid UserId) : ICurrentUser;
}

public sealed record SeededBook(Guid BookId, Guid[] ParagraphIds, Guid TargetParagraphId, int Start, int End, string Selected);

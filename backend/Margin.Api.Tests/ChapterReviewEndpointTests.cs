using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Margin.Api.Ai;
using Margin.Api.ChapterReviews;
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

public sealed class ChapterReviewEndpointTests
{
    [Fact]
    public async Task Existing_review_routes_reject_a_mismatched_chapter_id()
    {
        using var factory = new ReviewApiFactory();
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();
        using var started = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/start",
            new { requestId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
        started.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var reviewId = json.RootElement.GetProperty("id").GetGuid();

        using var response = await client.GetAsync(
            $"/api/books/{seeded.BookId}/chapters/{Guid.NewGuid()}/review/{reviewId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("question")]
    [InlineData("summary")]
    public async Task Legacy_invalid_assessment_output_is_sanitized_and_does_not_persist(string itemKind)
    {
        using var factory = new ReviewApiFactory();
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();
        using var started = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/start",
            new { requestId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
        started.EnsureSuccessStatusCode();
        using var startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var reviewId = startedJson.RootElement.GetProperty("id").GetGuid();
        var questionId = startedJson.RootElement.GetProperty("questions")[0].GetProperty("id").GetGuid();
        var submitPath = itemKind == "question"
            ? $"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}/questions/{questionId}/submit"
            : $"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}/summary/submit";
        const string writing = "A preserved response about the section.";

        using var response = await client.PostAsJsonAsync(submitPath,
            new { text = writing, submissionId = Guid.NewGuid() }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var failure = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("review_invalid_output", failure.RootElement.GetProperty("code").GetString());
        Assert.Equal("invalid_json", failure.RootElement.GetProperty("validationReason").GetString());
        Assert.DoesNotContain("not json", failure.RootElement.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
        Assert.Empty(await db.ChapterReviewAnswers.Where(x => x.Question.ReviewId == reviewId).ToArrayAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await db.ChapterReviewSummaryAttempts.Where(x => x.ReviewId == reviewId).ToArrayAsync(TestContext.Current.CancellationToken));
        var saved = await db.ChapterReviews.Include(x => x.Questions).SingleAsync(x => x.Id == reviewId, TestContext.Current.CancellationToken);
        Assert.Equal(ChapterReviewStatus.InProgress, saved.Status);
        Assert.Equal(writing, itemKind == "question" ? saved.Questions.Single(x => x.Id == questionId).DraftAnswer : saved.SummaryDraft);
        Assert.Null(itemKind == "question" ? saved.Questions.Single(x => x.Id == questionId).AssessmentAttemptId : saved.SummaryAssessmentAttemptId);
        Assert.Null(itemKind == "question" ? saved.Questions.Single(x => x.Id == questionId).AssessmentInputHash : saved.SummaryAssessmentInputHash);
        Assert.Null(itemKind == "question" ? saved.Questions.Single(x => x.Id == questionId).AssessmentLeaseExpiresAt : saved.SummaryAssessmentLeaseExpiresAt);
        Assert.Equal(1, factory.Ai.AssessmentCalls);
    }

    [Theory]
    [InlineData("invalid_status", "invalid_understanding_status")]
    [InlineData("empty_citations", "missing_source_paragraph_ids")]
    [InlineData("unknown_citation", "unknown_source_paragraph_id")]
    [InlineData("out_of_question_citation", "unknown_source_paragraph_id")]
    [InlineData("malformed_citation", "invalid_json")]
    public async Task Legacy_invalid_assessment_conditions_return_fixed_sanitized_reasons(string mode, string expectedReason)
    {
        using var factory = new ReviewApiFactory(mode);
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();
        using var started = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/start",
            new { requestId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
        started.EnsureSuccessStatusCode();
        using var startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var reviewId = startedJson.RootElement.GetProperty("id").GetGuid();
        var questionId = startedJson.RootElement.GetProperty("questions")[0].GetProperty("id").GetGuid();

        using var response = await client.PostAsJsonAsync(
            $"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}/questions/{questionId}/submit",
            new { text = "A submitted answer that must remain private.", submissionId = Guid.NewGuid() }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var failure = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(expectedReason, failure.RootElement.GetProperty("validationReason").GetString());
        Assert.DoesNotContain("submitted answer", failure.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, factory.Ai.AssessmentCalls);
    }

    [Theory]
    [InlineData("missing_field", "unavailable", false)]
    [InlineData("missing_spelling", "partial", true)]
    [InlineData("missing_grammar_corrections", "partial", true)]
    [InlineData("missing_unclear_wording", "partial", true)]
    public async Task Legacy_optional_writing_feedback_omissions_preserve_valid_understanding(string mode, string availability, bool grammarAvailable)
    {
        using var factory = new ReviewApiFactory(mode);
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();
        using var started = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/start",
            new { requestId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
        started.EnsureSuccessStatusCode();
        using var startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var reviewId = startedJson.RootElement.GetProperty("id").GetGuid();
        var questionId = startedJson.RootElement.GetProperty("questions")[0].GetProperty("id").GetGuid();

        using var response = await client.PostAsJsonAsync(
            $"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}/questions/{questionId}/submit",
            new { text = "A submitted answer with valid understanding.", submissionId = Guid.NewGuid() }, TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        using var saved = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var writing = saved.RootElement.GetProperty("questions")[0].GetProperty("feedback").GetProperty("writing");
        Assert.Equal(availability, writing.GetProperty("availability").GetString());
        Assert.Equal(grammarAvailable, writing.GetProperty("grammarFeedbackAvailable").GetBoolean());
        Assert.Equal(1, factory.Ai.AssessmentCalls);
    }

    [Fact]
    public async Task Legacy_revision_with_unavailable_writing_feedback_saves_valid_understanding_once()
    {
        using var factory = new ReviewApiFactory("revision_invalid_once");
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();
        using var started = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/start",
            new { requestId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
        started.EnsureSuccessStatusCode();
        using var startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var reviewId = startedJson.RootElement.GetProperty("id").GetGuid();
        var questionId = startedJson.RootElement.GetProperty("questions")[0].GetProperty("id").GetGuid();
        var path = $"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}/questions/{questionId}/submit";
        using (var first = await client.PostAsJsonAsync(path,
            new { text = "The first saved response connects practice with progress.", submissionId = Guid.NewGuid() }, TestContext.Current.CancellationToken))
            first.EnsureSuccessStatusCode();
        var revisionId = Guid.NewGuid();
        const string revision = "The revised response adds a clearer explanation of progress.";

        using var revised = await client.PostAsJsonAsync(path,
            new { text = revision, submissionId = revisionId }, TestContext.Current.CancellationToken);
        revised.EnsureSuccessStatusCode();
        Assert.Equal(2, factory.Ai.AssessmentCalls);
        using (var reopened = await client.GetAsync(
            $"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}", TestContext.Current.CancellationToken))
            reopened.EnsureSuccessStatusCode();
        Assert.Equal(2, factory.Ai.AssessmentCalls);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            var question = await db.ChapterReviewQuestions.Include(x => x.Answers).SingleAsync(x => x.Id == questionId, TestContext.Current.CancellationToken);
            Assert.Equal(2, question.Answers.Count);
            Assert.Equal(revision, question.Answers.OrderBy(x => x.Revision).Last().Response);
            Assert.Null(question.DraftAnswer);
            Assert.Null(question.AssessmentAttemptId);
            Assert.Null(question.AssessmentInputHash);
            Assert.Null(question.AssessmentLeaseExpiresAt);
        }

        using var duplicate = await client.PostAsJsonAsync(path,
            new { text = revision, submissionId = revisionId }, TestContext.Current.CancellationToken);
        duplicate.EnsureSuccessStatusCode();
        Assert.Equal(2, factory.Ai.AssessmentCalls);
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<MarginDbContext>();
        var saved = await verifyDb.ChapterReviewQuestions.Include(x => x.Answers).SingleAsync(x => x.Id == questionId, TestContext.Current.CancellationToken);
        Assert.Equal(2, saved.Answers.Count);
        Assert.Equal(revision, saved.Answers.OrderBy(x => x.Revision).Last().Response);
        Assert.Null(saved.DraftAnswer);
    }

    [Theory]
    [InlineData("malformed_json", "invalid_json")]
    [InlineData("batch_null_content", "missing_content")]
    [InlineData("batch_missing_item", "missing_item_id")]
    [InlineData("batch_duplicate_item", "duplicate_item_id")]
    [InlineData("batch_unexpected_item", "unexpected_item_id")]
    [InlineData("batch_missing_sources", "missing_source_paragraph_ids")]
    [InlineData("batch_unknown_source", "unknown_source_paragraph_id")]
    [InlineData("batch_cross_item_source", "source_paragraph_id_outside_item")]
    public async Task Batch_invalid_output_has_a_fixed_sanitized_reason_and_preserves_every_draft(string mode, string expectedReason)
    {
        using var factory = new ReviewApiFactory(mode);
        var seeded = await factory.SeedAsync();
        using var client = factory.CreateClient();
        using var started = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/start",
            new { requestId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
        started.EnsureSuccessStatusCode();
        using var startedJson = JsonDocument.Parse(await started.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var reviewId = startedJson.RootElement.GetProperty("id").GetGuid();
        var questions = startedJson.RootElement.GetProperty("questions").EnumerateArray()
            .Select((question, index) => new { Id = question.GetProperty("id").GetGuid(), Text = $"Preserved draft {index + 1} about the section." }).ToArray();
        foreach (var question in questions)
        {
            using var saved = await client.PutAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}/questions/{question.Id}/draft",
                new { text = question.Text }, TestContext.Current.CancellationToken);
            saved.EnsureSuccessStatusCode();
        }
        const string summary = "Preserved summary draft about the section.";
        using (var saved = await client.PutAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}/summary/draft",
            new { text = summary }, TestContext.Current.CancellationToken)) saved.EnsureSuccessStatusCode();
        var responses = questions.Select(question => new { kind = "question", questionId = (Guid?)question.Id, text = question.Text, submissionId = Guid.NewGuid(), baseRevision = (int?)null })
            .Append(new { kind = "summary", questionId = (Guid?)null, text = summary, submissionId = Guid.NewGuid(), baseRevision = (int?)null }).ToArray();

        using var response = await client.PostAsJsonAsync($"/api/books/{seeded.BookId}/chapters/{seeded.ChapterId}/review/{reviewId}/submit",
            new { requestId = Guid.NewGuid(), responses }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var failure = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("review_invalid_output", failure.RootElement.GetProperty("code").GetString());
        Assert.Equal(expectedReason, failure.RootElement.GetProperty("validationReason").GetString());
        Assert.DoesNotContain("Preserved draft", failure.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
        Assert.Empty(await db.ChapterReviewAnswers.Where(x => x.Question.ReviewId == reviewId).ToArrayAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await db.ChapterReviewSummaryAttempts.Where(x => x.ReviewId == reviewId).ToArrayAsync(TestContext.Current.CancellationToken));
        var savedReview = await db.ChapterReviews.Include(x => x.Questions).SingleAsync(x => x.Id == reviewId, TestContext.Current.CancellationToken);
        Assert.Equal(questions.Select(x => x.Text), savedReview.Questions.OrderBy(x => x.Order).Select(x => x.DraftAnswer));
        Assert.Equal(summary, savedReview.SummaryDraft);
        Assert.Null(savedReview.BatchAssessmentAttemptId);
        Assert.Null(savedReview.BatchAssessmentInputHash);
        Assert.Null(savedReview.BatchAssessmentLeaseExpiresAt);
        Assert.Equal(1, factory.Ai.AssessmentCalls);
    }

    private sealed class ReviewApiFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection connection = new("Data Source=:memory:");
        private readonly Guid ownerId = Guid.NewGuid();
        public InvalidLegacyAssessmentAiClient Ai { get; }

        public ReviewApiFactory(string mode = "malformed_json")
        {
            Ai = new InvalidLegacyAssessmentAiClient(mode);
            connection.Open();
        }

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
                services.RemoveAll<IAiClient>();
                services.AddSingleton<IAiClient>(Ai);
            });
        }

        public async Task<(Guid BookId, Guid ChapterId)> SeedAsync()
        {
            _ = CreateClient();
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var bookId = Guid.NewGuid();
            var chapterId = Guid.NewGuid();
            var paragraphs = Enumerable.Range(0, 3).Select(index => new Paragraph
            {
                Id = Guid.NewGuid(), BookId = bookId, ReadingOrder = index, PageNumber = index + 1,
                PageParagraphIndex = 0, Text = $"Source paragraph {index + 1} connects practice with progress."
            }).ToArray();
            db.Books.Add(new Book { Id = bookId, OwnerId = ownerId, Title = "Review fixture", OriginalFileName = "fixture.pdf", StorageKey = "fixture", ProcessingStatus = ProcessingStatus.Ready });
            db.Paragraphs.AddRange(paragraphs);
            Ai.OutOfQuestionCitation = paragraphs[1].Id;
            db.Chapters.Add(new Chapter { Id = chapterId, BookId = bookId, Order = 0, Title = "Learning section", Kind = ReadingSectionKind.Chapter,
                StartParagraphId = paragraphs[0].Id, StartReadingOrder = 0, EndReadingOrder = 2 });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            return (bookId, chapterId);
        }
    }

    public sealed class InvalidLegacyAssessmentAiClient(string mode) : IAiClient
    {
        private readonly DeterministicTestAiClient generation = new();
        public int AssessmentCalls { get; private set; }
        public Guid OutOfQuestionCitation { get; set; }
        public bool IsConfigured => true;
        public string ProviderLabel => "invalid-output-fixture";
        public string Model => "fixture-v1";
        public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            if (operation == "chapter_review_assessment_batch") return BatchAssessment(input, cancellationToken);
            if (operation != "chapter_review_assessment") return generation.CompleteStructuredAsync(operation, input, cancellationToken);
            AssessmentCalls++;
            if (mode == "malformed_json") return Task.FromResult("not json");
            if (mode == "revision_invalid_once" && AssessmentCalls != 2)
                return generation.CompleteStructuredAsync(operation, input, cancellationToken);
            var assessment = Assert.IsType<ChapterReviewAssessmentInput>(input);
            var output = new Dictionary<string, object?>
            {
                ["understandingStatus"] = "understood",
                ["understandingFeedback"] = "The response identifies the main idea.",
                ["grammarFeedback"] = "The response is readable.",
                ["spellingCorrections"] = Array.Empty<object>(),
                ["grammarCorrections"] = Array.Empty<object>(),
                ["unclearWordingSuggestions"] = Array.Empty<object>(),
                ["sourceParagraphIds"] = assessment.SourceParagraphIds.Take(1).ToArray()
            };
            if (mode == "missing_field") output.Remove("grammarFeedback");
            if (mode == "revision_invalid_once") output.Remove("grammarFeedback");
            if (mode == "invalid_status") output["understandingStatus"] = "mostly_correct";
            if (mode == "missing_spelling") output.Remove("spellingCorrections");
            if (mode == "missing_grammar_corrections") output.Remove("grammarCorrections");
            if (mode == "missing_unclear_wording") output.Remove("unclearWordingSuggestions");
            if (mode == "empty_citations") output["sourceParagraphIds"] = Array.Empty<Guid>();
            if (mode == "unknown_citation") output["sourceParagraphIds"] = new[] { Guid.NewGuid() };
            if (mode == "out_of_question_citation") output["sourceParagraphIds"] = new[] { OutOfQuestionCitation };
            if (mode == "malformed_citation") output["sourceParagraphIds"] = new[] { 42 };
            return Task.FromResult(JsonSerializer.Serialize(output));
        }

        private async Task<string> BatchAssessment(object input, CancellationToken cancellationToken)
        {
            AssessmentCalls++;
            if (mode == "malformed_json") return "not json";
            if (mode == "batch_null_content") return "null";
            var raw = await generation.CompleteStructuredAsync("chapter_review_assessment_batch", input, cancellationToken);
            var output = JsonSerializer.Deserialize<ChapterReviewBatchAssessmentOutput>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var results = output.Results.ToArray();
            if (mode == "batch_missing_item") results = results.Skip(1).ToArray();
            else if (mode == "batch_duplicate_item") results[1] = results[0];
            else if (mode == "batch_unexpected_item") results[0] = results[0] with { ItemId = Guid.NewGuid().ToString("N") };
            else if (mode == "batch_missing_sources") results[0] = results[0] with { SourceParagraphIds = [] };
            else if (mode == "batch_unknown_source") results[0] = results[0] with { SourceParagraphIds = [Guid.NewGuid()] };
            else if (mode == "batch_cross_item_source") results[0] = results[0] with { SourceParagraphIds = results[1].SourceParagraphIds };
            return JsonSerializer.Serialize(new ChapterReviewBatchAssessmentOutput(results), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
    }

    private sealed record TestCurrentUser(Guid UserId) : ICurrentUser;
}

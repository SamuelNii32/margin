using Margin.Api.Ai;
using Margin.Api.ChapterReviews;
using Margin.Api.Data;
using Margin.Api.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Margin.Api.Configuration;
using System.Data.Common;
using System.Text.Json;

namespace Margin.Api.Tests;

public sealed class ChapterReviewServiceTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly DbContextOptions<MarginDbContext> options;
    private readonly Guid owner = Guid.NewGuid();
    private readonly Guid bookId = Guid.NewGuid();
    private readonly Guid chapterId = Guid.NewGuid();
    private readonly Guid[] paragraphIds = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    public ChapterReviewServiceTests()
    {
        connection.Open();
        options = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection).Options;
        using var db = new MarginDbContext(options); db.Database.EnsureCreated();
        db.Books.Add(new Book { Id = bookId, OwnerId = owner, Title = "Review fixture", OriginalFileName = "fixture.pdf", StorageKey = "fixture", ProcessingStatus = ProcessingStatus.Ready });
        for (var i = 0; i < paragraphIds.Length; i++) db.Paragraphs.Add(new Paragraph { Id = paragraphIds[i], BookId = bookId, ReadingOrder = i, PageNumber = i + 1, PageParagraphIndex = 0, Text = $"The section idea {i} explains how practice connects to progress." });
        db.Chapters.Add(new Chapter { Id = chapterId, BookId = bookId, Order = 0, Title = "Learning chapter", Kind = ReadingSectionKind.Chapter, StartParagraphId = paragraphIds[0], StartReadingOrder = 0, EndReadingOrder = 2 });
        db.SaveChanges();
    }

    [Fact]
    public async Task Generates_once_persists_drafts_feedback_and_completion()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.NotNull(review); Assert.Equal("ready", review.GenerationStatus); Assert.Equal(3, review.Questions.Count); Assert.NotEmpty(review.Summary.Prompt); Assert.Equal(1, ai.Calls);
        var repeated = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.Equal(review.Id, repeated!.Id); Assert.Equal(1, ai.Calls);
        var question = review.Questions[0];
        var drafted = await service.SaveQuestionDraftAsync(owner, bookId, review.Id, question.Id, "A saved draft before submission.", TestContext.Current.CancellationToken);
        Assert.Equal("A saved draft before submission.", drafted!.Questions[0].Draft);
        foreach (var item in review.Questions)
            review = await service.SubmitQuestionAsync(owner, bookId, review.Id, item.Id, new("The main idea connects practice and progress clearly.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        review = await service.SubmitSummaryAsync(owner, bookId, review.Id, new("The section explains how practice supports progress over time.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        Assert.Equal("completed", review!.Status);
        Assert.All(review.Questions, item => Assert.Equal("understood", item.Feedback!.Status));
        Assert.Equal("understood", review.Summary.Feedback!.Status);
    }

    [Fact]
    public async Task Batch_drafting_makes_no_calls_and_submission_grades_four_responses_once()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var callsAfterGeneration = ai.Calls;
        foreach (var question in review!.Questions)
            review = await service.SaveQuestionDraftAsync(owner, bookId, review.Id, question.Id,
                $"Draft answer {question.Order} connects practice and progress.", TestContext.Current.CancellationToken);
        review = await service.SaveSummaryDraftAsync(owner, bookId, review.Id,
            "A draft summary connects practice with progress.", TestContext.Current.CancellationToken);
        Assert.Equal(callsAfterGeneration, ai.Calls);
        var request = new SubmitReviewBatchRequest(Guid.NewGuid(),
            review!.Questions.Select(q => new ReviewBatchResponseRequest("question", q.Id, q.Draft!, Guid.NewGuid()))
                .Append(new("summary", null, review.Summary.Draft!, Guid.NewGuid())).ToArray());
        var assessed = await service.SubmitBatchAsync(owner, bookId, review.Id, request, TestContext.Current.CancellationToken);
        var duplicate = await service.SubmitBatchAsync(owner, bookId, review.Id, request, TestContext.Current.CancellationToken);
        Assert.Equal(callsAfterGeneration + 1, ai.Calls);
        Assert.Equal("completed", assessed!.Status);
        Assert.Equal(assessed.UpdatedAt, duplicate!.UpdatedAt);
    }

    [Fact]
    public async Task Batch_persists_exact_spelling_and_grammar_anchors_and_revision_replaces_only_changed_markings()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var answer = "The concious redesign cut offs unnecessary time and it also rids of distractions.";
        var request = Batch(review!) with
        {
            Responses = Batch(review!).Responses.Select((item, index) => index == 0 ? item with { Text = answer } : item).ToArray()
        };

        review = await service.SubmitBatchAsync(owner, bookId, review.Id, request, TestContext.Current.CancellationToken);

        var writing = review!.Questions[0].Feedback!.Writing;
        var spelling = Assert.Single(writing.Spelling);
        Assert.Equal(answer.IndexOf("concious", StringComparison.Ordinal), spelling.StartOffset);
        Assert.Equal("The correct spelling includes ‘sc’.", spelling.Explanation);
        Assert.Equal(2, writing.GrammarCorrections.Count);
        Assert.All(writing.GrammarCorrections, item => Assert.Equal(item.Original, answer[item.StartOffset!.Value..item.EndOffset!.Value]));
        var calls = ai.Calls;

        var revisedText = "The conscious redesign removes unnecessary time and gets rid of distractions.";
        var revision = new SubmitReviewBatchRequest(Guid.NewGuid(),
        [new("question", review.Questions[0].Id, revisedText, Guid.NewGuid(), review.Questions[0].Revision)]);
        var revised = await service.SubmitBatchAsync(owner, bookId, review.Id, revision, TestContext.Current.CancellationToken);

        Assert.Equal(calls + 1, ai.Calls);
        Assert.Empty(revised!.Questions[0].Feedback!.Writing.Spelling);
        Assert.Empty(revised.Questions[0].Feedback.Writing.GrammarCorrections);
        Assert.Equal(answer, (await db.ChapterReviewAnswers.Where(x => x.QuestionId == review.Questions[0].Id)
            .OrderBy(x => x.Revision).FirstAsync(TestContext.Current.CancellationToken)).Response);
    }

    [Fact]
    public async Task Missing_or_invalid_offsets_anchor_only_an_exact_unique_match_and_revisions_use_their_own_text()
    {
        var ai = new MissingOffsetWritingAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var unique = "A Unicode \U0001F4A1 example shows which makes bad habit to do in the sentence.";
        var repeated = "One bad habit and another bad habit appear in this response.";
        var overlapping = "The redesign cut offs unnecessary time in this example.";
        var request = Batch(review!) with
        {
            Responses = Batch(review!).Responses.Select((item, index) => index switch
            {
                0 => item with { Text = unique },
                1 => item with { Text = repeated },
                2 => item with { Text = overlapping },
                _ => item
            }).ToArray()
        };

        review = await service.SubmitBatchAsync(owner, bookId, review.Id, request, TestContext.Current.CancellationToken);

        var uniqueCorrection = Assert.Single(review!.Questions[0].Feedback!.Writing.GrammarCorrections);
        Assert.Equal(unique.IndexOf("which makes bad habit to do", StringComparison.Ordinal), uniqueCorrection.StartOffset);
        Assert.Equal(uniqueCorrection.StartOffset + uniqueCorrection.Original.Length, uniqueCorrection.EndOffset);
        var ambiguousCorrection = Assert.Single(review.Questions[1].Feedback!.Writing.GrammarCorrections);
        Assert.Null(ambiguousCorrection.StartOffset);
        Assert.Null(ambiguousCorrection.EndOffset);
        Assert.NotNull(Assert.Single(review.Questions[2].Feedback!.Writing.Spelling).StartOffset);
        Assert.NotNull(Assert.Single(review.Questions[2].Feedback.Writing.GrammarCorrections).StartOffset);
        var initial = await db.ChapterReviewAnswers.SingleAsync(x => x.QuestionId == review.Questions[0].Id, TestContext.Current.CancellationToken);
        var initialWriting = JsonSerializer.Deserialize<ReviewWritingCorrections>(initial.WritingCorrectionsJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var calls = ai.BatchCalls;

        // Historical structured feedback may have been saved before deterministic anchoring existed.
        // Derive its display anchor during reads without mutating the persisted assessment or calling AI.
        initial.WritingCorrectionsJson = JsonSerializer.Serialize(initialWriting with
        {
            Grammar = initialWriting.Grammar!.Select(x => x with { StartOffset = null, EndOffset = null }).ToArray()
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.ChangeTracker.Clear();
        var reopened = await service.GetAsync(owner, bookId, review.Id, TestContext.Current.CancellationToken);
        Assert.Equal(calls, ai.BatchCalls);
        Assert.DoesNotContain(db.ChangeTracker.Entries(), entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
        var reopenedCorrection = Assert.Single(reopened!.Questions[0].Feedback!.Writing.GrammarCorrections);
        Assert.Equal(unique.IndexOf(reopenedCorrection.Original, StringComparison.Ordinal), reopenedCorrection.StartOffset);
        var unchangedStored = await db.ChapterReviewAnswers.AsNoTracking().SingleAsync(x => x.QuestionId == review.Questions[0].Id, TestContext.Current.CancellationToken);
        var unchangedCorrection = JsonSerializer.Deserialize<ReviewWritingCorrections>(unchangedStored.WritingCorrectionsJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Grammar!.Single();
        Assert.Null(unchangedCorrection.StartOffset);
        Assert.Null(unchangedCorrection.EndOffset);

        var revisedText = "After rereading, \U0001F4A1 which makes bad habit to do remains the phrase to revise.";
        var revision = new SubmitReviewBatchRequest(Guid.NewGuid(),
            [new("question", reopened.Questions[0].Id, revisedText, Guid.NewGuid(), reopened.Questions[0].Revision)]);
        var revised = await service.SubmitBatchAsync(owner, bookId, review.Id, revision, TestContext.Current.CancellationToken);

        Assert.Equal(calls + 1, ai.BatchCalls);
        var revisedCorrection = Assert.Single(revised!.Questions[0].Feedback!.Writing.GrammarCorrections);
        Assert.Equal(revisedText.IndexOf("which makes bad habit to do", StringComparison.Ordinal), revisedCorrection.StartOffset);
        Assert.NotEqual(initialWriting.Grammar!.Single().StartOffset, revisedCorrection.StartOffset);
        var saved = await db.ChapterReviewAnswers.Where(x => x.QuestionId == review.Questions[0].Id).OrderBy(x => x.Revision).ToArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, saved.Length);
        Assert.Equal(unique, saved[0].Response);
        Assert.Equal(revisedText, saved[1].Response);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Batch_rejects_empty_question_or_summary_before_any_grading_call(bool emptySummary)
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var callsAfterGeneration = ai.Calls;
        var request = Batch(review!);
        var target = emptySummary ? request.Responses.Count - 1 : 0;
        var responses = request.Responses.Select((response, index) => index == target ? response with { Text = "   " } : response).ToArray();

        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitBatchAsync(owner, bookId, review.Id,
            request with { Responses = responses }, TestContext.Current.CancellationToken));

        Assert.Equal(callsAfterGeneration, ai.Calls);
        Assert.Empty(await db.ChapterReviewAnswers.ToArrayAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await db.ChapterReviewSummaryAttempts.ToArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Batch_rejects_duplicate_summary_shape_before_any_grading_call()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var callsAfterGeneration = ai.Calls;
        var valid = Batch(review!);
        var malformed = valid.Responses.Take(2).Append(valid.Responses[^1]).Append(valid.Responses[^1] with { SubmissionId = Guid.NewGuid() }).ToArray();

        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitBatchAsync(owner, bookId, review.Id,
            valid with { Responses = malformed }, TestContext.Current.CancellationToken));

        Assert.Equal(callsAfterGeneration, ai.Calls);
    }

    [Fact]
    public async Task Batch_save_failure_survives_reload_and_retry_saves_without_another_ai_call()
    {
        var protection = new EphemeralDataProtectionProvider();
        var ai = new DeterministicTestAiClient();
        Guid reviewId; SubmitReviewBatchRequest request;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            reviewId = review!.Id; request = Batch(review);
        }
        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection).AddInterceptors(new FailAnswerInsertInterceptor(3)).Options;
        string token;
        await using (var failing = new MarginDbContext(failingOptions))
        {
            var service = new ChapterReviewService(failing, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
            var failed = await service.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken);
            Assert.Equal("review_batch_save_failed", failed!.BatchFailureCode); token = failed.BatchRecoveryToken!;
            Assert.Equal(2, ai.Calls);
        }
        await using var reloaded = new MarginDbContext(options);
        var resumed = new ChapterReviewService(reloaded, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
        await Assert.ThrowsAsync<ArgumentException>(() => resumed.RetryBatchSaveAsync(Guid.NewGuid(), bookId, reviewId, token, TestContext.Current.CancellationToken));
        var saved = await resumed.RetryBatchSaveAsync(owner, bookId, reviewId, token, TestContext.Current.CancellationToken);
        var duplicate = await resumed.RetryBatchSaveAsync(owner, bookId, reviewId, token, TestContext.Current.CancellationToken);
        Assert.Equal("completed", saved!.Status); Assert.Equal(saved.UpdatedAt, duplicate!.UpdatedAt); Assert.Equal(2, ai.Calls);
    }

    [Fact]
    public async Task Batch_save_recovery_rejects_an_expired_payload_without_an_ai_call()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        var protection = new EphemeralDataProtectionProvider(); var ai = new DeterministicTestAiClient();
        Guid reviewId; SubmitReviewBatchRequest request;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, ai, protection, Options.Create(new AiOptions { SaveRecoveryMinutes = 5 }), clock, NullLogger<ChapterReviewService>.Instance);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            reviewId = review!.Id; request = Batch(review);
        }
        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection).AddInterceptors(new FailAnswerInsertInterceptor(3)).Options;
        string token;
        await using (var failing = new MarginDbContext(failingOptions))
        {
            var service = new ChapterReviewService(failing, ai, protection, Options.Create(new AiOptions { SaveRecoveryMinutes = 5 }), clock, NullLogger<ChapterReviewService>.Instance);
            token = (await service.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken))!.BatchRecoveryToken!;
        }
        clock.Advance(TimeSpan.FromMinutes(6)); var calls = ai.Calls;
        await using var verify = new MarginDbContext(options);
        var resumed = new ChapterReviewService(verify, ai, protection, Options.Create(new AiOptions { SaveRecoveryMinutes = 5 }), clock, NullLogger<ChapterReviewService>.Instance);
        await Assert.ThrowsAsync<ArgumentException>(() => resumed.RetryBatchSaveAsync(owner, bookId, reviewId, token, TestContext.Current.CancellationToken));
        Assert.Equal(calls, ai.Calls);
    }

    [Fact]
    public async Task Batch_save_recovery_preserves_unavailable_writing_state_without_another_provider_call()
    {
        var protection = new EphemeralDataProtectionProvider();
        var ai = new OptionalWritingFeedbackAiClient("missing_grammar");
        Guid reviewId; SubmitReviewBatchRequest request;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            reviewId = review!.Id; request = Batch(review);
        }
        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection).AddInterceptors(new FailAnswerInsertInterceptor(3)).Options;
        string token;
        await using (var failing = new MarginDbContext(failingOptions))
        {
            var service = new ChapterReviewService(failing, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
            var failed = await service.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken);
            Assert.Equal("review_batch_save_failed", failed!.BatchFailureCode);
            token = failed.BatchRecoveryToken!;
        }
        Assert.Equal(1, ai.BatchCalls);

        await using var recoveredDb = new MarginDbContext(options);
        var resumed = new ChapterReviewService(recoveredDb, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
        var recovered = await resumed.RetryBatchSaveAsync(owner, bookId, reviewId, token, TestContext.Current.CancellationToken);

        Assert.Equal(1, ai.BatchCalls);
        var recoveredFeedback = recovered!.Questions[0].Feedback!;
        Assert.Equal("unavailable", recoveredFeedback.Writing.Availability);
        Assert.False(recoveredFeedback.Writing.GrammarFeedbackAvailable);
    }

    [Fact]
    public async Task Feedback_explanation_is_account_scoped_cached_and_invalidated_by_revision()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
        var question = review!.Questions[0]; var calls = ai.Calls;
        Assert.Null(await service.ExplainQuestionFeedbackAsync(Guid.NewGuid(), bookId, review.Id, question.Id, Guid.NewGuid(), TestContext.Current.CancellationToken));
        var explained = await service.ExplainQuestionFeedbackAsync(owner, bookId, review.Id, question.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var cached = await service.ExplainQuestionFeedbackAsync(owner, bookId, review.Id, question.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.NotEmpty(explained!.Questions[0].Feedback!.Explanation!); Assert.Equal(explained.Questions[0].Feedback.Explanation, cached!.Questions[0].Feedback!.Explanation); Assert.Equal(calls + 1, ai.Calls);
        var summary = await service.ExplainSummaryFeedbackAsync(owner, bookId, review.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var cachedSummary = await service.ExplainSummaryFeedbackAsync(owner, bookId, review.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.NotEmpty(summary!.Summary.Feedback!.Explanation!); Assert.Equal(summary.Summary.Feedback.Explanation, cachedSummary!.Summary.Feedback!.Explanation);
        var revised = await service.SubmitQuestionAsync(owner, bookId, review.Id, question.Id,
            new("A changed response about practice and progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        Assert.Null(revised!.Questions[0].Feedback!.Explanation);
        await service.ExplainQuestionFeedbackAsync(owner, bookId, review.Id, question.Id, Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.Equal(calls + 4, ai.Calls);
    }

    [Fact]
    public async Task Batch_grading_and_revision_keep_structured_sources_but_remove_internal_ids_from_feedback_prose()
    {
        var legitimateGuid = Guid.NewGuid();
        var ai = new CitationLeakingAiClient(paragraphIds[0], legitimateGuid);
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var initial = Batch(review!);
        initial = initial with { Responses = initial.Responses.Select((response, index) => index == 0
            ? response with { Text = "Practice connects progress, but it is a sort of thing I understood nonconcious." }
            : response).ToArray() };

        review = await service.SubmitBatchAsync(owner, bookId, review!.Id, initial, TestContext.Current.CancellationToken);

        var feedback = review!.Questions[0].Feedback!;
        Assert.DoesNotContain(paragraphIds[0].ToString(), JsonSerializer.Serialize(feedback), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(legitimateGuid.ToString(), feedback.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([1], feedback.SourcePages);
        Assert.Equal("nonconscious", feedback.Writing.Spelling.Single().Correction);
        Assert.Equal("You may mean a repeated habit or response.", feedback.Writing.UnclearWording.Single().Suggestion);
        var firstSaved = await db.ChapterReviewAnswers.SingleAsync(x => x.QuestionId == review.Questions[0].Id, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(paragraphIds[0].ToString(), firstSaved.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);

        var revision = new SubmitReviewBatchRequest(Guid.NewGuid(),
        [
            new("question", review.Questions[0].Id,
                "A revised answer connects deliberate practice to progress, though it remains a sort of thing nonconcious.",
                Guid.NewGuid(), review.Questions[0].Revision)
        ]);
        var revised = await service.SubmitBatchAsync(owner, bookId, review.Id, revision, TestContext.Current.CancellationToken);

        Assert.Equal(2, ai.BatchCalls);
        Assert.Equal(1, revised!.Questions[0].Revision);
        Assert.DoesNotContain(paragraphIds[0].ToString(), JsonSerializer.Serialize(revised.Questions[0].Feedback), StringComparison.OrdinalIgnoreCase);
        Assert.Equal([1], revised.Questions[0].Feedback!.SourcePages);
    }

    [Fact]
    public async Task Individual_legacy_grading_removes_internal_ids_from_prose_without_weakening_structured_sources()
    {
        var legitimateGuid = Guid.NewGuid();
        var ai = new CitationLeakingAiClient(paragraphIds[0], legitimateGuid);
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        var assessed = await service.SubmitQuestionAsync(owner, bookId, review!.Id, review.Questions[0].Id,
            new("Practice connects progress, though it is a sort of thing nonconcious.", Guid.NewGuid()), TestContext.Current.CancellationToken);

        var feedback = assessed!.Questions[0].Feedback!;
        Assert.Equal(1, ai.IndividualCalls);
        Assert.DoesNotContain(paragraphIds[0].ToString(), JsonSerializer.Serialize(feedback), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(legitimateGuid.ToString(), feedback.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([1], feedback.SourcePages);
        Assert.Equal("nonconscious", feedback.Writing.Spelling.Single().Correction);
        Assert.Equal("You may mean a repeated habit or response.", feedback.Writing.UnclearWording.Single().Suggestion);
    }

    [Fact]
    public async Task Existing_saved_feedback_and_new_explanations_hide_only_known_internal_ids_without_rewriting_history()
    {
        var legitimateGuid = Guid.NewGuid();
        var initialAi = new DeterministicTestAiClient();
        Guid reviewId; Guid questionId;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, initialAi, TimeProvider.System);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
            reviewId = review!.Id; questionId = review.Questions[0].Id;
            var answer = await setup.ChapterReviewAnswers.SingleAsync(x => x.QuestionId == questionId, TestContext.Current.CancellationToken);
            answer.UnderstandingFeedback = $"You understood the idea [{paragraphIds[0]}]. Reference code {legitimateGuid} remains.";
            answer.GrammarFeedback = $"Grammar is clear ({paragraphIds[0]}).";
            answer.WritingCorrectionsJson = JsonSerializer.Serialize(new ReviewWritingCorrections(
                [new("word", $"correction [{paragraphIds[0]}]")],
                [new("phrase", $"suggestion [{paragraphIds[0]}]")]));
            answer.FeedbackExplanation = $"Historical explanation [{paragraphIds[0]}].";
            answer.FeedbackExplanationVersionHash = "stale";
            var summary = await setup.ChapterReviewSummaryAttempts.SingleAsync(x => x.ReviewId == reviewId, TestContext.Current.CancellationToken);
            summary.UnderstandingFeedback = $"Summary feedback [{paragraphIds[0]}].";
            summary.FeedbackExplanation = null;
            summary.FeedbackExplanationVersionHash = null;
            await setup.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var ai = new CitationLeakingAiClient(paragraphIds[0], legitimateGuid);
        await using var db = new MarginDbContext(options);
        var serviceUnderTest = new ChapterReviewService(db, ai, TimeProvider.System);
        var reopened = await serviceUnderTest.GetAsync(owner, bookId, reviewId, TestContext.Current.CancellationToken);
        var feedback = reopened!.Questions[0].Feedback!;
        Assert.DoesNotContain(paragraphIds[0].ToString(), JsonSerializer.Serialize(feedback), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(legitimateGuid.ToString(), feedback.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([1], feedback.SourcePages);
        var raw = await db.ChapterReviewAnswers.AsNoTracking().SingleAsync(x => x.QuestionId == questionId, TestContext.Current.CancellationToken);
        Assert.Contains(paragraphIds[0].ToString(), raw.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);

        var explainedQuestion = await serviceUnderTest.ExplainQuestionFeedbackAsync(owner, bookId, reviewId, questionId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var explainedSummary = await serviceUnderTest.ExplainSummaryFeedbackAsync(owner, bookId, reviewId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal(2, ai.ExplanationCalls);
        Assert.All(ai.ExplanationInputs, input => Assert.DoesNotContain(paragraphIds[0].ToString(), JsonSerializer.Serialize(input), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(paragraphIds[0].ToString(), explainedQuestion!.Questions[0].Feedback!.Explanation!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(legitimateGuid.ToString(), explainedQuestion.Questions[0].Feedback!.Explanation!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(paragraphIds[0].ToString(), explainedSummary!.Summary.Feedback!.Explanation!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Concurrent_feedback_explanation_reservation_suppresses_a_duplicate_provider_call()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
        var answer = await db.ChapterReviewAnswers.SingleAsync(x => x.QuestionId == review.Questions[0].Id, TestContext.Current.CancellationToken);
        answer.ExplanationAttemptId = Guid.NewGuid();
        answer.ExplanationInputHash = "active";
        answer.ExplanationLeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var calls = ai.Calls;

        var duplicate = await service.ExplainQuestionFeedbackAsync(owner, bookId, review!.Id, review.Questions[0].Id,
            Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Null(duplicate!.Questions[0].Feedback!.Explanation);
        Assert.Equal(calls, ai.Calls);
    }

    [Theory]
    [InlineData("null_content", "missing_content")]
    [InlineData("missing_results", "missing_results")]
    [InlineData("null_result", "missing_result")]
    [InlineData("blank_item_id", "missing_item_id")]
    [InlineData("missing", "missing_item_id")]
    [InlineData("duplicate", "duplicate_item_id")]
    [InlineData("unexpected", "unexpected_item_id")]
    public async Task Batch_rejects_invalid_result_identity_with_a_fixed_reason_atomically(string mode, string expectedReason)
    {
        var ai = new InvalidBatchAiClient(mode);
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var exception = await Assert.ThrowsAsync<ReviewAssessmentValidationException>(() => service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken));
        Assert.Equal(expectedReason, exception.Reason);
        Assert.Empty(await db.ChapterReviewAnswers.ToArrayAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await db.ChapterReviewSummaryAttempts.ToArrayAsync(TestContext.Current.CancellationToken));
        db.ChangeTracker.Clear();
        var unchanged = await db.ChapterReviews.SingleAsync(x => x.Id == review!.Id, TestContext.Current.CancellationToken);
        Assert.Null(unchanged.BatchAssessmentAttemptId);
        Assert.Null(unchanged.BatchAssessmentInputHash);
        Assert.Null(unchanged.BatchAssessmentLeaseExpiresAt);
        Assert.Equal(1, ai.BatchCalls);
    }

    [Fact]
    public async Task Batch_timeout_preserves_drafts_and_never_retries_automatically()
    {
        var ai = new BatchFailureAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        foreach (var question in review!.Questions) review = await service.SaveQuestionDraftAsync(owner, bookId, review.Id, question.Id, "Saved draft response.", TestContext.Current.CancellationToken);
        var request = Batch(review);
        var failed = await service.SubmitBatchAsync(owner, bookId, review.Id, request, TestContext.Current.CancellationToken);
        Assert.Equal("review_batch_outcome_unknown", failed!.BatchFailureCode);
        var reopened = await service.GetAsync(owner, bookId, review.Id, TestContext.Current.CancellationToken);
        Assert.All(reopened!.Questions, question => Assert.Equal("Saved draft response.", question.Draft));
        var afterRefreshRetry = await service.SubmitBatchAsync(owner, bookId, review.Id, Batch(reopened), TestContext.Current.CancellationToken);
        Assert.Equal("review_batch_outcome_unknown", afterRefreshRetry!.BatchFailureCode);
        Assert.Equal(1, ai.BatchCalls);
    }

    [Fact]
    public async Task Batch_length_exhaustion_preserves_drafts_and_never_retries_automatically()
    {
        var ai = new BatchIncompleteAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        foreach (var question in review!.Questions)
            review = await service.SaveQuestionDraftAsync(owner, bookId, review.Id, question.Id, "Saved draft before an incomplete provider response.", TestContext.Current.CancellationToken);
        review = await service.SaveSummaryDraftAsync(owner, bookId, review.Id, "Saved summary before an incomplete provider response.", TestContext.Current.CancellationToken);
        var request = Batch(review!);

        var error = await Assert.ThrowsAsync<AiProviderException>(() => service.SubmitBatchAsync(owner, bookId, review!.Id, request, TestContext.Current.CancellationToken));

        Assert.Equal("ai_incomplete_output", error.Code);
        Assert.Equal(1, ai.BatchCalls);
        var reopened = await service.GetAsync(owner, bookId, review!.Id, TestContext.Current.CancellationToken);
        Assert.All(reopened!.Questions, question => Assert.Equal("Saved draft before an incomplete provider response.", question.Draft));
        Assert.Equal("Saved summary before an incomplete provider response.", reopened.Summary.Draft);
        Assert.Empty(await db.ChapterReviewAnswers.ToArrayAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await db.ChapterReviewSummaryAttempts.ToArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Batch_preserves_unchanged_legacy_feedback_and_grades_only_missing_items()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var savedText = "An existing answer connects practice and progress.";
        review = await service.SubmitQuestionAsync(owner, bookId, review!.Id, review.Questions[0].Id, new(savedText, Guid.NewGuid()), TestContext.Current.CancellationToken);
        var responses = review!.Questions.Select((question, index) => new ReviewBatchResponseRequest("question", question.Id,
            index == 0 ? savedText : $"New answer {index} connects practice and progress.", Guid.NewGuid()))
            .Append(new("summary", null, "A new summary connects practice and progress.", Guid.NewGuid())).ToArray();
        var completed = await service.SubmitBatchAsync(owner, bookId, review.Id, new(Guid.NewGuid(), responses), TestContext.Current.CancellationToken);
        Assert.Equal(3, ai.Calls);
        Assert.Equal(0, completed!.Questions[0].Revision);
        Assert.Single(await db.ChapterReviewAnswers.Where(x => x.QuestionId == review.Questions[0].Id).ToArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Explanation_failure_preserves_the_saved_grade_and_allows_explicit_retry()
    {
        var ai = new ExplanationFailureAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
        var before = review!.Questions[0].Feedback!;
        await Assert.ThrowsAsync<AiProviderException>(() => service.ExplainQuestionFeedbackAsync(owner, bookId, review.Id, review.Questions[0].Id, Guid.NewGuid(), TestContext.Current.CancellationToken));
        var after = await service.GetAsync(owner, bookId, review.Id, TestContext.Current.CancellationToken);
        Assert.Equal(before.Status, after!.Questions[0].Feedback!.Status); Assert.Equal(before.UnderstandingFeedback, after.Questions[0].Feedback!.UnderstandingFeedback);
        Assert.Null(after.Questions[0].Feedback!.Explanation); Assert.Equal(1, ai.ExplanationCalls);
    }

    private static SubmitReviewBatchRequest Batch(ChapterReviewDto review) => new(Guid.NewGuid(),
        review.Questions.Select(q => new ReviewBatchResponseRequest("question", q.Id, $"Answer {q.Order} connects practice and progress clearly.", Guid.NewGuid()))
            .Append(new("summary", null, "The section connects practice and progress over time.", Guid.NewGuid())).ToArray());

    [Theory]
    [InlineData("missing_grammar")]
    [InlineData("null_grammar")]
    [InlineData("empty_grammar")]
    public async Task Batch_saves_valid_understanding_when_grammar_feedback_is_unavailable(string mode)
    {
        var ai = new OptionalWritingFeedbackAiClient(mode);
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        var assessed = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);

        Assert.Equal(1, ai.BatchCalls);
        Assert.Equal("completed", assessed!.Status);
        var feedback = assessed.Questions[0].Feedback!;
        Assert.Equal("understood", feedback.Status);
        Assert.Equal("unavailable", feedback.Writing.Availability);
        Assert.False(feedback.Writing.GrammarFeedbackAvailable);
        Assert.Null(feedback.Writing.Grammar);
    }

    [Fact]
    public async Task Batch_distinguishes_confirmed_no_writing_errors_from_unavailable_feedback()
    {
        var ai = new OptionalWritingFeedbackAiClient("no_errors");
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        var assessed = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
        var writing = assessed!.Questions[0].Feedback!.Writing;

        Assert.Equal("available", writing.Availability);
        Assert.True(writing.GrammarFeedbackAvailable);
        Assert.Equal("No grammar issues found in this response.", writing.Grammar);
    }

    [Fact]
    public async Task Batch_marks_null_optional_correction_collections_partial_without_losing_understanding()
    {
        var ai = new OptionalWritingFeedbackAiClient("null_corrections");
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        var assessed = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
        var feedback = assessed!.Questions[0].Feedback!;

        Assert.Equal("understood", feedback.Status);
        Assert.Equal("partial", feedback.Writing.Availability);
        Assert.True(feedback.Writing.GrammarFeedbackAvailable);
        Assert.Empty(feedback.Writing.Spelling);
        Assert.Empty(feedback.Writing.GrammarCorrections);
    }

    [Fact]
    public async Task Batch_omits_one_invalid_optional_correction_and_preserves_independently_valid_correction()
    {
        var ai = new OptionalWritingFeedbackAiClient("mixed_corrections");
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        var assessed = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
        var writing = assessed!.Questions[0].Feedback!.Writing;

        Assert.Equal("partial", writing.Availability);
        var correction = Assert.Single(writing.Spelling);
        Assert.Equal("Answer", correction.Original);
        Assert.Equal("answer", correction.Correction);
        Assert.DoesNotContain(writing.Spelling, x => x.Original == "not in answer");
    }

    [Theory]
    [InlineData("invalid_status", "invalid_understanding_status")]
    [InlineData("missing_understanding", "missing_understanding_feedback")]
    [InlineData("invalid_citation", "unknown_source_paragraph_id")]
    [InlineData("cross_item_citation", "source_paragraph_id_outside_item")]
    public async Task Batch_still_rejects_invalid_essential_assessment_atomically(string mode, string expectedReason)
    {
        var ai = new OptionalWritingFeedbackAiClient(mode);
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        var exception = await Assert.ThrowsAsync<ReviewAssessmentValidationException>(() => service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken));
        Assert.Equal(expectedReason, exception.Reason);
        var reopened = await service.GetAsync(owner, bookId, review!.Id, TestContext.Current.CancellationToken);

        Assert.Equal(1, ai.BatchCalls);
        Assert.All(reopened!.Questions, question => Assert.Null(question.SubmittedText));
        Assert.Null(reopened.Summary.SubmittedText);
        Assert.NotEqual("completed", reopened.Status);
    }

    [Fact]
    public async Task Invalid_batch_revision_preserves_prior_feedback_and_retries_only_when_explicitly_resubmitted()
    {
        var initialAi = new DeterministicTestAiClient();
        Guid reviewId;
        Guid questionId;
        string savedText;
        string savedFeedback;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, initialAi, TimeProvider.System);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
            reviewId = review!.Id;
            questionId = review.Questions[0].Id;
            savedText = review.Questions[0].SubmittedText!;
            savedFeedback = review.Questions[0].Feedback!.UnderstandingFeedback;
        }

        var invalidAi = new OptionalWritingFeedbackAiClient("invalid_status");
        await using var db = new MarginDbContext(options);
        var resumed = new ChapterReviewService(db, invalidAi, TimeProvider.System);
        var request = new SubmitReviewBatchRequest(Guid.NewGuid(),
            [new("question", questionId, "A revised response that should not replace saved work until validation succeeds.", Guid.NewGuid(), 0)]);

        var first = await Assert.ThrowsAsync<ReviewAssessmentValidationException>(() =>
            resumed.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken));
        Assert.Equal("invalid_understanding_status", first.Reason);
        var reopened = await resumed.GetAsync(owner, bookId, reviewId, TestContext.Current.CancellationToken);
        Assert.Equal(savedText, reopened!.Questions[0].SubmittedText);
        Assert.Equal(savedFeedback, reopened.Questions[0].Feedback!.UnderstandingFeedback);
        Assert.Equal(1, invalidAi.BatchCalls);
        db.ChangeTracker.Clear();
        var stored = await db.ChapterReviews.SingleAsync(x => x.Id == reviewId, TestContext.Current.CancellationToken);
        Assert.Null(stored.BatchAssessmentAttemptId);
        Assert.Null(stored.BatchAssessmentInputHash);
        Assert.Null(stored.BatchAssessmentLeaseExpiresAt);

        var explicitRetry = await Assert.ThrowsAsync<ReviewAssessmentValidationException>(() =>
            resumed.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken));
        Assert.Equal("invalid_understanding_status", explicitRetry.Reason);
        Assert.Equal(2, invalidAi.BatchCalls);
    }

    [Fact]
    public async Task Multiple_revisions_are_assessed_once_while_unchanged_items_are_not_reassessed()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
        var callsAfterInitial = ai.Calls;
        var unchanged = new SubmitReviewBatchRequest(Guid.NewGuid(),
            [new("question", review!.Questions[2].Id, review.Questions[2].SubmittedText!, Guid.NewGuid(), review.Questions[2].Revision)]);

        var same = await service.SubmitBatchAsync(owner, bookId, review.Id, unchanged, TestContext.Current.CancellationToken);
        Assert.Equal(callsAfterInitial, ai.Calls);
        Assert.Equal(0, same!.Questions[2].Revision);

        var requestId = Guid.NewGuid();
        var revisionRequest = new SubmitReviewBatchRequest(requestId,
        [
            new("question", review.Questions[0].Id, "A nonconcious habit can become conscious through practice and progress.", Guid.NewGuid(), review.Questions[0].Revision),
            new("question", review.Questions[1].Id, "This sort of thing connects deliberate practice with lasting progress.", Guid.NewGuid(), review.Questions[1].Revision),
            new("summary", null, "The revised summary connects practice, feedback, and progress.", Guid.NewGuid(), review.Summary.Revision)
        ]);
        var revised = await service.SubmitBatchAsync(owner, bookId, review.Id, revisionRequest, TestContext.Current.CancellationToken);
        var duplicate = await service.SubmitBatchAsync(owner, bookId, review.Id, revisionRequest, TestContext.Current.CancellationToken);

        Assert.Equal(callsAfterInitial + 1, ai.Calls);
        Assert.Equal(1, revised!.Questions[0].Revision);
        Assert.Equal(1, revised.Questions[1].Revision);
        Assert.Equal(0, revised.Questions[2].Revision);
        Assert.Equal(1, revised.Summary.Revision);
        Assert.Equal("nonconcious", revised.Questions[0].Feedback!.Writing.Spelling.Single().Original);
        Assert.Equal("nonconscious", revised.Questions[0].Feedback!.Writing.Spelling.Single().Correction);
        Assert.Contains("may mean", revised.Questions[1].Feedback!.Writing.UnclearWording.Single().Suggestion, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(revised.UpdatedAt, duplicate!.UpdatedAt);

        var callsAfterRevision = ai.Calls;
        var reopened = await service.GetAsync(owner, bookId, review.Id, TestContext.Current.CancellationToken);
        Assert.Equal(callsAfterRevision, ai.Calls);
        Assert.Equal(1, reopened!.Questions[0].Revision);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitBatchAsync(owner, bookId, review.Id,
            new(Guid.NewGuid(), [new("question", review.Questions[0].Id, "A stale changed response about progress.", Guid.NewGuid(), 0)]), TestContext.Current.CancellationToken));
        Assert.Equal(callsAfterRevision, ai.Calls);
    }

    [Fact]
    public async Task Reusing_a_saved_submission_id_with_different_text_is_rejected_without_grading()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var first = Batch(review!);
        review = await service.SubmitBatchAsync(owner, bookId, review.Id, first, TestContext.Current.CancellationToken);
        var calls = ai.Calls;

        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitBatchAsync(owner, bookId, review!.Id,
            new(Guid.NewGuid(), [first.Responses[0] with { Text = "Different writing using an already completed submission identifier." }]),
            TestContext.Current.CancellationToken));

        Assert.Equal(calls, ai.Calls);
        Assert.Equal(first.Responses[0].Text, review!.Questions[0].SubmittedText);
    }

    [Fact]
    public async Task Revision_timeout_preserves_previous_assessment_and_does_not_retry()
    {
        var initialAi = new DeterministicTestAiClient();
        Guid reviewId; Guid questionId; string original;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, initialAi, TimeProvider.System);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
            reviewId = review!.Id; questionId = review.Questions[0].Id; original = review.Questions[0].SubmittedText!;
        }
        var failingAi = new BatchFailureAiClient();
        await using var db = new MarginDbContext(options);
        var resumed = new ChapterReviewService(db, failingAi, TimeProvider.System);
        var request = new SubmitReviewBatchRequest(Guid.NewGuid(),
            [new("question", questionId, "A changed response that remains safely drafted after timeout.", Guid.NewGuid(), 0)]);

        var failed = await resumed.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken);
        var reopened = await resumed.GetAsync(owner, bookId, reviewId, TestContext.Current.CancellationToken);

        Assert.Equal("review_batch_outcome_unknown", failed!.BatchFailureCode);
        Assert.Equal(original, failed.Questions[0].SubmittedText);
        Assert.Equal(original, reopened!.Questions[0].SubmittedText);
        Assert.Equal(1, failingAi.BatchCalls);
        var duplicate = await resumed.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken);
        Assert.Equal("review_batch_outcome_unknown", duplicate!.BatchFailureCode);
        Assert.Equal(1, failingAi.BatchCalls);
    }

    [Theory]
    [InlineData("spelling")]
    [InlineData("grammar")]
    public async Task Malformed_optional_revision_correction_is_omitted_while_valid_understanding_saves(string category)
    {
        var initialAi = new DeterministicTestAiClient();
        Guid reviewId; Guid questionId; string original;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, initialAi, TimeProvider.System);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
            reviewId = review!.Id; questionId = review.Questions[0].Id; original = review.Questions[0].SubmittedText!;
        }
        var malformedAi = new InvalidWritingCorrectionAiClient(category);
        await using var db = new MarginDbContext(options);
        var resumed = new ChapterReviewService(db, malformedAi, TimeProvider.System);

        var revised = await resumed.SubmitBatchAsync(owner, bookId, reviewId,
            new(Guid.NewGuid(), [new("question", questionId, "A valid changed response about practice and progress.", Guid.NewGuid(), 0)]),
            TestContext.Current.CancellationToken);
        var reopened = await resumed.GetAsync(owner, bookId, reviewId, TestContext.Current.CancellationToken);

        Assert.Equal(1, malformedAi.BatchCalls);
        Assert.NotEqual(original, reopened!.Questions[0].SubmittedText);
        Assert.Equal(1, reopened.Questions[0].Revision);
        var revisedFeedback = reopened.Questions[0].Feedback!;
        Assert.Equal("partial", revisedFeedback.Writing.Availability);
        Assert.Empty(category == "grammar" ? revisedFeedback.Writing.GrammarCorrections : revisedFeedback.Writing.Spelling);
        Assert.Equal(revised!.UpdatedAt, reopened.UpdatedAt);
    }

    [Fact]
    public async Task Batch_revision_accepts_only_an_exact_verbatim_unclear_wording_quote_and_deduplicates_the_saved_submission()
    {
        var initialAi = new DeterministicTestAiClient();
        Guid reviewId; Guid questionId;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, initialAi, TimeProvider.System);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
            reviewId = review!.Id; questionId = review.Questions[0].Id;
        }
        var ai = new WordingQuoteAiClient("exact");
        await using var db = new MarginDbContext(options);
        var serviceUnderTest = new ChapterReviewService(db, ai, TimeProvider.System);
        const string revisedText = "I describe this as “Deliberate Practice” — a repeatable path to progress.";
        var request = new SubmitReviewBatchRequest(Guid.NewGuid(),
            [new("question", questionId, revisedText, Guid.NewGuid(), 0)]);

        var revised = await serviceUnderTest.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken);
        var duplicate = await serviceUnderTest.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken);

        Assert.Equal(1, ai.BatchCalls);
        Assert.Equal(1, revised!.Questions[0].Revision);
        Assert.Equal("“Deliberate Practice” —", revised.Questions[0].Feedback!.Writing.UnclearWording.Single().Original);
        Assert.Equal(revised.UpdatedAt, duplicate!.UpdatedAt);
    }

    [Theory]
    [InlineData("normalized")]
    [InlineData("swapped")]
    public async Task Batch_revision_omits_non_verbatim_or_cross_item_wording_without_rejecting_valid_understanding(string mode)
    {
        var initialAi = new DeterministicTestAiClient();
        Guid reviewId; Guid firstId; Guid secondId; string firstSaved; string secondSaved; string firstFeedback; string secondFeedback;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, initialAi, TimeProvider.System);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
            reviewId = review!.Id; firstId = review.Questions[0].Id; secondId = review.Questions[1].Id;
            firstSaved = review.Questions[0].SubmittedText!; secondSaved = review.Questions[1].SubmittedText!;
            firstFeedback = review.Questions[0].Feedback!.UnderstandingFeedback;
            secondFeedback = review.Questions[1].Feedback!.UnderstandingFeedback;
        }
        var ai = new WordingQuoteAiClient(mode);
        await using var db = new MarginDbContext(options);
        var serviceUnderTest = new ChapterReviewService(db, ai, TimeProvider.System);
        const string firstRevision = "I describe this as “Deliberate Practice” — a repeatable path to progress.";
        const string secondRevision = "A separate answer uses the phrase patient reflection to explain progress.";
        await serviceUnderTest.SaveQuestionDraftAsync(owner, bookId, reviewId, firstId, firstRevision, TestContext.Current.CancellationToken);
        await serviceUnderTest.SaveQuestionDraftAsync(owner, bookId, reviewId, secondId, secondRevision, TestContext.Current.CancellationToken);
        var request = new SubmitReviewBatchRequest(Guid.NewGuid(),
        [
            new("question", firstId, firstRevision, Guid.NewGuid(), 0),
            new("question", secondId, secondRevision, Guid.NewGuid(), 0)
        ]);

        await serviceUnderTest.SubmitBatchAsync(owner, bookId, reviewId, request, TestContext.Current.CancellationToken);
        var reopened = await serviceUnderTest.GetAsync(owner, bookId, reviewId, TestContext.Current.CancellationToken);

        Assert.Equal(1, ai.BatchCalls);
        Assert.Equal(firstRevision, reopened!.Questions[0].SubmittedText);
        Assert.Equal(secondRevision, reopened.Questions[1].SubmittedText);
        var firstRevisedFeedback = reopened.Questions[0].Feedback!;
        Assert.Empty(firstRevisedFeedback.Writing.UnclearWording);
        Assert.Equal("partial", firstRevisedFeedback.Writing.Availability);
        Assert.Null(reopened.Questions[0].Draft);
        Assert.Null(reopened.Questions[1].Draft);
        Assert.Equal(1, reopened.Questions[0].Revision);
        Assert.Equal(1, reopened.Questions[1].Revision);
        var saved = await db.ChapterReviews.AsNoTracking().SingleAsync(x => x.Id == reviewId, TestContext.Current.CancellationToken);
        Assert.Null(saved.BatchAssessmentAttemptId);
        Assert.Null(saved.BatchAssessmentInputHash);
        Assert.Null(saved.BatchAssessmentLeaseExpiresAt);
    }

    [Fact]
    public async Task Revision_batch_save_failure_preserves_old_feedback_and_recovers_without_another_call()
    {
        var protection = new EphemeralDataProtectionProvider();
        var ai = new DeterministicTestAiClient();
        Guid reviewId; Guid questionId; string original;
        await using (var setup = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(setup, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
            reviewId = review!.Id; questionId = review.Questions[0].Id; original = review.Questions[0].SubmittedText!;
        }
        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection).AddInterceptors(new FailAnswerInsertInterceptor(3)).Options;
        string token;
        await using (var failing = new MarginDbContext(failingOptions))
        {
            var service = new ChapterReviewService(failing, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
            var failed = await service.SubmitBatchAsync(owner, bookId, reviewId,
                new(Guid.NewGuid(), [new("question", questionId, "A revised answer connects practice with durable progress.", Guid.NewGuid(), 0)]), TestContext.Current.CancellationToken);
            Assert.Equal("review_batch_save_failed", failed!.BatchFailureCode);
            Assert.Equal(original, failed.Questions[0].SubmittedText);
            Assert.Equal(0, failed.Questions[0].Revision);
            token = failed.BatchRecoveryToken!;
        }
        var callsAfterGeneration = ai.Calls;
        await using var recoveredDb = new MarginDbContext(options);
        var recoveredService = new ChapterReviewService(recoveredDb, ai, protection, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<ChapterReviewService>.Instance);
        var recovered = await recoveredService.RetryBatchSaveAsync(owner, bookId, reviewId, token, TestContext.Current.CancellationToken);
        Assert.Equal(callsAfterGeneration, ai.Calls);
        Assert.Equal(1, recovered!.Questions[0].Revision);
        Assert.Equal("A revised answer connects practice with durable progress.", recovered.Questions[0].SubmittedText);
    }

    [Fact]
    public async Task Historical_writing_feedback_remains_readable_without_invented_corrections_or_ai_calls()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        review = await service.SubmitBatchAsync(owner, bookId, review!.Id, Batch(review), TestContext.Current.CancellationToken);
        await db.ChapterReviewAnswers.Where(x => x.QuestionId == review!.Questions[0].Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.WritingCorrectionsJson, (string?)null), TestContext.Current.CancellationToken);
        await db.ChapterReviewSummaryAttempts.Where(x => x.ReviewId == review!.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.WritingCorrectionsJson, (string?)null), TestContext.Current.CancellationToken);
        var calls = ai.Calls; db.ChangeTracker.Clear();

        var historical = await service.GetAsync(owner, bookId, review.Id, TestContext.Current.CancellationToken);

        Assert.Equal(calls, ai.Calls);
        Assert.False(historical!.Questions[0].Feedback!.Writing.IsStructured);
        Assert.Empty(historical.Questions[0].Feedback.Writing.Spelling);
        Assert.NotEmpty(historical.Questions[0].Feedback.Writing.Grammar);
        Assert.False(historical.Summary.Feedback!.Writing.IsStructured);
    }

    [Fact]
    public async Task Reopening_and_reloading_a_completed_review_returns_all_saved_feedback_without_AI_calls()
    {
        var ai = new DeterministicTestAiClient();
        Guid reviewId;
        await using (var db = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(db, ai, TimeProvider.System);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            foreach (var item in review!.Questions)
                review = await service.SubmitQuestionAsync(owner, bookId, review.Id, item.Id,
                    new($"Saved answer for question {item.Order + 1} about practice and progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);
            review = await service.SubmitSummaryAsync(owner, bookId, review.Id,
                new("Saved summary connecting practice with lasting progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);
            Assert.Equal("completed", review!.Status);
            reviewId = review.Id;
        }

        var callsAfterCompletion = ai.Calls;
        await using var reloadedDb = new MarginDbContext(options);
        var reloadedService = new ChapterReviewService(reloadedDb, ai, TimeProvider.System);
        var reopened = await reloadedService.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var reloaded = await reloadedService.GetAsync(owner, bookId, reviewId, TestContext.Current.CancellationToken);

        Assert.Equal(callsAfterCompletion, ai.Calls);
        Assert.Equal(reviewId, reopened!.Id);
        Assert.Equal("completed", reloaded!.Status);
        Assert.Equal(3, reloaded.Questions.Count);
        Assert.All(reloaded.Questions, question =>
        {
            Assert.NotEmpty(question.SubmittedText!);
            Assert.NotNull(question.Feedback);
        });
        Assert.NotEmpty(reloaded.Summary.SubmittedText!);
        Assert.NotNull(reloaded.Summary.Feedback);
    }

    [Fact]
    public async Task Legacy_needs_revisit_can_reopen_revise_an_earlier_answer_and_reload_without_regeneration()
    {
        var ai = new DeterministicTestAiClient();
        Guid reviewId;
        Guid firstQuestionId;
        await using (var db = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(db, ai, TimeProvider.System);
            var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            firstQuestionId = review!.Questions[0].Id;
            review = await service.SubmitQuestionAsync(owner, bookId, review.Id, firstQuestionId,
                new("This is a contradictory answer about the section.", Guid.NewGuid()), TestContext.Current.CancellationToken);
            foreach (var question in review!.Questions.Skip(1))
                review = await service.SubmitQuestionAsync(owner, bookId, review.Id, question.Id,
                    new($"Saved answer for question {question.Order + 1} connects practice and progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);
            review = await service.SubmitSummaryAsync(owner, bookId, review.Id,
                new("Saved summary connecting practice with lasting progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);

            Assert.Equal("needsrevisit", review!.Status);
            Assert.Equal("needs_revision", review.Questions[0].Feedback!.Status);
            reviewId = review.Id;
        }

        var callsAfterLegacyAssessment = ai.Calls;
        await using (var reopenedDb = new MarginDbContext(options))
        {
            var service = new ChapterReviewService(reopenedDb, ai, TimeProvider.System);
            var reopened = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

            Assert.Equal(callsAfterLegacyAssessment, ai.Calls);
            Assert.Equal(reviewId, reopened!.Id);
            Assert.Equal("needsrevisit", reopened.Status);
            Assert.Equal(3, reopened.Questions.Count);
            Assert.All(reopened.Questions, question =>
            {
                Assert.NotEmpty(question.SubmittedText!);
                Assert.NotNull(question.Feedback);
            });
            Assert.NotEmpty(reopened.Summary.SubmittedText!);
            Assert.NotNull(reopened.Summary.Feedback);

            var revised = await service.SubmitQuestionAsync(owner, bookId, reviewId, firstQuestionId,
                new("The revised answer explains how practice connects to progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);
            Assert.Equal(callsAfterLegacyAssessment + 1, ai.Calls);
            Assert.Equal("completed", revised!.Status);
            Assert.Equal(1, revised.Questions[0].Revision);
            Assert.Equal("The revised answer explains how practice connects to progress.", revised.Questions[0].SubmittedText);
            Assert.Equal("understood", revised.Questions[0].Feedback!.Status);
        }

        var callsAfterRevision = ai.Calls;
        await using var reloadedDb = new MarginDbContext(options);
        var reloadedService = new ChapterReviewService(reloadedDb, ai, TimeProvider.System);
        var reloaded = await reloadedService.GetAsync(owner, bookId, reviewId, TestContext.Current.CancellationToken);

        Assert.Equal(callsAfterRevision, ai.Calls);
        Assert.Equal("completed", reloaded!.Status);
        Assert.Equal(3, reloaded.Questions.Count);
        Assert.Equal(1, reloaded.Questions[0].Revision);
        Assert.All(reloaded.Questions, question => Assert.NotNull(question.Feedback));
        Assert.NotNull(reloaded.Summary.Feedback);
    }

    [Fact]
    public async Task Three_questions_and_summary_preserve_distinct_understanding_and_grammar_results()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        review = await service.SubmitQuestionAsync(owner, bookId, review!.Id, review.Questions[0].Id,
            new("A correct answer explains how practice connects to progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        review = await service.SubmitQuestionAsync(owner, bookId, review!.Id, review.Questions[1].Id,
            new("This is a partial answer about practice.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        review = await service.SubmitQuestionAsync(owner, bookId, review!.Id, review.Questions[2].Id,
            new("This is a contradictory answer about the section.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        review = await service.SubmitSummaryAsync(owner, bookId, review!.Id,
            new("The correct central idea is here despite grammar mistakes.", Guid.NewGuid()), TestContext.Current.CancellationToken);

        Assert.Equal("understood", review!.Questions[0].Feedback!.Status);
        Assert.Equal("partially_understood", review.Questions[1].Feedback!.Status);
        Assert.Contains("did not explain", review.Questions[1].Feedback!.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("needs_revision", review.Questions[2].Feedback!.Status);
        Assert.Equal("understood", review.Summary.Feedback!.Status);
        Assert.Contains("grammar errors", review.Summary.Feedback.GrammarFeedback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(5, ai.Calls);
    }

    [Theory]
    [InlineData("I don't know", "needs_revision", "okay not to know")]
    [InlineData("xqzvplm", "needs_revision", "does not communicate")]
    [InlineData("asdfghjkl", "needs_revision", "does not communicate")]
    [InlineData("unrelated writing about a football score", "needs_revision", "does not yet explain")]
    [InlineData("This is a contradictory answer about the section.", "needs_revision", "does not yet explain")]
    [InlineData("This is a partial answer about practice.", "partially_understood", "did not explain")]
    public async Task Difficult_answers_receive_safe_specific_assessment(string answer, string status, string feedbackFragment)
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var assessed = await service.SubmitQuestionAsync(owner, bookId, review!.Id, review.Questions[0].Id,
            new(answer, Guid.NewGuid()), TestContext.Current.CancellationToken);

        Assert.Equal(status, assessed!.Questions[0].Feedback!.Status);
        Assert.Contains(feedbackFragment, assessed.Questions[0].Feedback!.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, ai.Calls);
    }

    [Fact]
    public async Task Repeating_the_question_is_not_treated_as_understanding()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var question = review!.Questions[0];

        var assessed = await service.SubmitQuestionAsync(owner, bookId, review.Id, question.Id,
            new(question.Prompt, Guid.NewGuid()), TestContext.Current.CancellationToken);

        Assert.Equal("needs_revision", assessed!.Questions[0].Feedback!.Status);
        Assert.Contains("repeats the question", assessed.Questions[0].Feedback!.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, ai.Calls);
    }

    [Fact]
    public async Task Honest_unknown_summary_is_saved_as_needs_revision_with_grounded_help()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        foreach (var question in review!.Questions)
            review = await service.SubmitQuestionAsync(owner, bookId, review.Id, question.Id,
                new("A correct answer connects practice with lasting progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);

        review = await service.SubmitSummaryAsync(owner, bookId, review!.Id,
            new("I don't know", Guid.NewGuid()), TestContext.Current.CancellationToken);

        Assert.Equal("needsrevisit", review!.Status);
        Assert.Equal("needs_revision", review.Summary.Feedback!.Status);
        Assert.Contains("section’s key idea", review.Summary.Feedback.UnderstandingFeedback, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(5, ai.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\t")]
    public async Task Empty_answers_are_rejected_before_AI(string answer)
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitQuestionAsync(owner, bookId, review!.Id, review.Questions[0].Id,
            new(answer, Guid.NewGuid()), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitSummaryAsync(owner, bookId, review!.Id,
            new(answer, Guid.NewGuid()), TestContext.Current.CancellationToken));
        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Failed_revision_preserves_previous_saved_answer_and_feedback()
    {
        var ai = new FailSelectedAssessmentAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        review = await service.SubmitQuestionAsync(owner, bookId, review!.Id, review.Questions[0].Id,
            new("A correct saved answer about practice and progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        var saved = review!.Questions[0];

        await Assert.ThrowsAsync<AiProviderException>(() => service.SubmitQuestionAsync(owner, bookId, review.Id, saved.Id,
            new("fixture:fail revision while keeping the old answer", Guid.NewGuid()), TestContext.Current.CancellationToken));
        var reopened = await service.GetAsync(owner, bookId, review.Id, TestContext.Current.CancellationToken);

        Assert.Equal(saved.SubmittedText, reopened!.Questions[0].SubmittedText);
        Assert.Equal(saved.Feedback!.Status, reopened.Questions[0].Feedback!.Status);
        Assert.Equal(saved.Feedback.UnderstandingFeedback, reopened.Questions[0].Feedback.UnderstandingFeedback);
        Assert.Equal(saved.Feedback.GrammarFeedback, reopened.Questions[0].Feedback.GrammarFeedback);
        Assert.Equal(saved.Feedback.SourcePages, reopened.Questions[0].Feedback.SourcePages);
        Assert.Equal(3, ai.Calls);
    }

    [Fact]
    public async Task Needs_revision_can_continue_anyway_without_losing_other_answers()
    {
        var ai = new DeterministicTestAiClient();
        await using var db = new MarginDbContext(options);
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        foreach (var item in review!.Questions)
            review = await service.SubmitQuestionAsync(owner, bookId, review.Id, item.Id, new(item.Order == 0 ? "needs revision" : "The key idea connects practice and progress clearly.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        review = await service.SubmitSummaryAsync(owner, bookId, review.Id, new("needs revision", Guid.NewGuid()), TestContext.Current.CancellationToken);
        Assert.Equal("needsrevisit", review!.Status); Assert.Equal("needs_revision", review.Questions[0].Feedback!.Status);
        var continued = await service.ContinueAnywayAsync(owner, bookId, review.Id, TestContext.Current.CancellationToken);
        Assert.Equal("needsrevisit", continued!.Status); Assert.NotNull(continued.Questions[1].Feedback);
    }

    [Fact]
    public async Task Concurrent_different_submission_ids_share_one_assessment_and_revision_remains_possible()
    {
        var setupAi = new DeterministicTestAiClient();
        await using (var setupDb = new MarginDbContext(options))
        {
            var setup = new ChapterReviewService(setupDb, setupAi, TimeProvider.System);
            _ = await setup.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        }

        var blocking = new BlockingReviewAiClient();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        await using var firstDb = new MarginDbContext(options);
        await using var secondDb = new MarginDbContext(options);
        var first = new ChapterReviewService(firstDb, blocking, TimeProvider.System);
        var second = new ChapterReviewService(secondDb, blocking, TimeProvider.System);
        var review = await first.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var question = review!.Questions[0];
        var firstTask = first.SubmitQuestionAsync(owner, bookId, review.Id, question.Id, new("A clear answer about the central idea.", firstId), TestContext.Current.CancellationToken);
        await blocking.AssessmentStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var secondResult = await second.SubmitQuestionAsync(owner, bookId, review.Id, question.Id, new("A clear answer about the central idea.", secondId), TestContext.Current.CancellationToken);
        Assert.NotNull(secondResult);
        Assert.Equal(1, blocking.AssessmentCalls);
        blocking.Release.TrySetResult(true);
        var firstResult = await firstTask;
        Assert.NotNull(firstResult);
        Assert.NotNull(firstResult!.Questions[0].Feedback);
        Assert.Equal(0, firstResult.Questions[0].Revision);

        var revision = await first.SubmitQuestionAsync(owner, bookId, review.Id, question.Id, new("A deliberate revised answer with more detail.", Guid.NewGuid()), TestContext.Current.CancellationToken);
        Assert.Equal(1, revision!.Questions[0].Revision);
        Assert.Equal(2, blocking.AssessmentCalls);
    }

    [Fact]
    public async Task Transient_feedback_save_retry_does_not_grade_twice()
    {
        Guid reviewId;
        Guid questionId;
        await using (var setupDb = new MarginDbContext(options))
        {
            var setup = new ChapterReviewService(setupDb, new DeterministicTestAiClient(), TimeProvider.System);
            var review = await setup.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            reviewId = review!.Id;
            questionId = review.Questions[0].Id;
        }

        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection)
            .AddInterceptors(new FailAnswerInsertOnceInterceptor()).Options;
        await using var db = new MarginDbContext(failingOptions);
        var ai = new DeterministicTestAiClient();
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var submission = Guid.NewGuid();

        var result = await service.SubmitQuestionAsync(owner, bookId, reviewId, questionId,
            new("A clear answer about practice and progress.", submission), TestContext.Current.CancellationToken);
        var duplicate = await service.SubmitQuestionAsync(owner, bookId, reviewId, questionId,
            new("Different text must not replace the saved response.", submission), TestContext.Current.CancellationToken);

        Assert.NotNull(result!.Questions[0].Feedback);
        Assert.Equal(result.Questions[0].SubmittedText, duplicate!.Questions[0].SubmittedText);
        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Transient_revision_save_failure_preserves_the_old_attempt_and_grades_the_revision_once()
    {
        Guid reviewId;
        Guid questionId;
        await using (var setupDb = new MarginDbContext(options))
        {
            var setup = new ChapterReviewService(setupDb, new DeterministicTestAiClient(), TimeProvider.System);
            var review = await setup.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
            questionId = review!.Questions[0].Id;
            review = await setup.SubmitQuestionAsync(owner, bookId, review.Id, questionId,
                new("The saved answer connects practice and progress.", Guid.NewGuid()), TestContext.Current.CancellationToken);
            reviewId = review!.Id;
        }

        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection)
            .AddInterceptors(new FailAnswerInsertOnceInterceptor()).Options;
        await using var db = new MarginDbContext(failingOptions);
        var ai = new DeterministicTestAiClient();
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var revised = await service.SubmitQuestionAsync(owner, bookId, reviewId, questionId,
            new("The revised answer explains the connection with more detail.", Guid.NewGuid()), TestContext.Current.CancellationToken);

        Assert.Equal(1, revised!.Questions[0].Revision);
        Assert.Equal("The revised answer explains the connection with more detail.", revised.Questions[0].SubmittedText);
        Assert.Equal(1, ai.Calls);
        Assert.Equal(2, await db.ChapterReviewAnswers.CountAsync(x => x.QuestionId == questionId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Oversized_section_is_rejected_before_generation_with_split_guidance()
    {
        await using (var db = new MarginDbContext(options))
        {
            var paragraph = await db.Paragraphs.SingleAsync(x => x.Id == paragraphIds[0]);
            paragraph.Text = new string('x', 120_001);
            await db.SaveChangesAsync();
        }
        await using var verifyDb = new MarginDbContext(options);
        var ai = new DeterministicTestAiClient();
        var service = new ChapterReviewService(verifyDb, ai, TimeProvider.System);
        var exception = await Assert.ThrowsAsync<ChapterReviewTooLargeException>(() => service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.Contains("Split it into smaller reading sections", exception.Message);
        Assert.Equal(0, ai.Calls);
    }

    [Theory]
    [InlineData("ai_provider_error", "review_provider_http_error", "none", "rejected the request")]
    [InlineData("ai_timeout", "review_provider_timeout", "none", "will not retry automatically")]
    [InlineData("ai_malformed_output", "review_invalid_output", "provider_envelope_missing_content", "could not validate")]
    [InlineData("ai_incomplete_output", "review_incomplete_output", "provider_incomplete_output", "stopped before completing the questions")]
    [InlineData("ai_refused", "review_provider_refused", "provider_refusal", "declined this request")]
    public async Task Generation_failures_are_specific_cached_and_never_retried_automatically(
        string providerCode, string expectedCode, string expectedValidationReason, string expectedMessage)
    {
        await using var db = new MarginDbContext(options);
        var ai = new FailingReviewAiClient(providerCode);
        var logger = new RecordingLogger<ChapterReviewService>();
        var service = new ChapterReviewService(db, ai, new EphemeralDataProtectionProvider(), Options.Create(new AiOptions()), TimeProvider.System, logger);
        var first = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var reopened = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal("failed", first!.GenerationStatus);
        Assert.Equal(expectedCode, first.GenerationFailureCode);
        Assert.Contains(expectedMessage, first.GenerationFailure, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(first.Id, reopened!.Id);
        Assert.Equal(1, ai.Calls);
        Assert.DoesNotContain("provider rejected secret body", first.GenerationFailure ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains(logger.Messages, message => message.Contains($"validationReason={expectedValidationReason}", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message => message.Contains("provider rejected secret body", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_generation_json_is_reported_as_invalid_output_without_background_retry()
    {
        await using var db = new MarginDbContext(options);
        var ai = new InvalidReviewAiClient();
        var service = new ChapterReviewService(db, ai, TimeProvider.System);
        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.Equal("review_invalid_output", review!.GenerationFailureCode);
        Assert.Equal(1, ai.Calls);
    }

    [Theory]
    [InlineData("invalid_json", "invalid_json")]
    [InlineData("wrong_question_count", "wrong_question_count")]
    [InlineData("empty_question_prompt", "empty_question_prompt")]
    [InlineData("empty_answer_guide", "empty_answer_guide")]
    [InlineData("missing_source_paragraph_ids", "missing_source_paragraph_ids")]
    [InlineData("unknown_source_paragraph_id", "unknown_source_paragraph_id")]
    [InlineData("malformed_source_paragraph_id", "malformed_source_paragraph_id")]
    [InlineData("empty_summary_prompt", "empty_summary_prompt")]
    [InlineData("empty_summary_guide", "empty_summary_guide")]
    public async Task Generation_validation_logs_only_a_fixed_reason_code(string scenario, string expectedReason)
    {
        await using var db = new MarginDbContext(options);
        var ai = new StaticReviewAiClient(InvalidGeneration(scenario));
        var logger = new RecordingLogger<ChapterReviewService>();
        var service = new ChapterReviewService(db, ai, new EphemeralDataProtectionProvider(), Options.Create(new AiOptions()), TimeProvider.System, logger);

        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal("review_invalid_output", review!.GenerationFailureCode);
        var log = Assert.Single(logger.Messages, message => message.Contains("Chapter review generation failed", StringComparison.Ordinal));
        Assert.Contains($"validationReason={expectedReason}", log, StringComparison.Ordinal);
        Assert.DoesNotContain("SENSITIVE_GENERATED_TEXT", log, StringComparison.Ordinal);
        if (scenario == "invalid_json")
        {
            Assert.Contains("jsonLineNumber=0", log, StringComparison.Ordinal);
            Assert.Contains("jsonBytePosition=1", log, StringComparison.Ordinal);
        }
        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Generation_uses_request_local_labels_and_maps_valid_references_back_to_paragraph_ids()
    {
        await using var db = new MarginDbContext(options);
        var ai = new CapturingSourceReferenceAiClient();
        var service = new ChapterReviewService(db, ai, TimeProvider.System);

        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal("ready", review!.GenerationStatus);
        Assert.Equal(["p1", "p2", "p3"], ai.SuppliedReferences);
        Assert.DoesNotContain(paragraphIds, id => ai.SerializedInput.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));
        var stored = await db.ChapterReviewQuestions.OrderBy(x => x.Order).ToArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(paragraphIds, stored.SelectMany(x => JsonSerializer.Deserialize<Guid[]>(x.SourceParagraphIdsJson)!).ToArray());
        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Out_of_chapter_paragraph_cannot_be_referenced_by_a_generation_label()
    {
        var outsideId = Guid.NewGuid();
        await using var db = new MarginDbContext(options);
        db.Paragraphs.Add(new Paragraph
        {
            Id = outsideId, BookId = bookId, ReadingOrder = 3, PageNumber = 4,
            PageParagraphIndex = 0, Text = "This paragraph belongs to the next section."
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var ai = new CapturingSourceReferenceAiClient("p4");
        var logger = new RecordingLogger<ChapterReviewService>();
        var service = new ChapterReviewService(db, ai, new EphemeralDataProtectionProvider(), Options.Create(new AiOptions()), TimeProvider.System, logger);

        var review = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal("failed", review!.GenerationStatus);
        Assert.Equal(["p1", "p2", "p3"], ai.SuppliedReferences);
        Assert.DoesNotContain(outsideId.ToString(), ai.SerializedInput, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(logger.Messages, message => message.Contains("validationReason=unknown_source_paragraph_id", StringComparison.Ordinal));
        Assert.Empty(await db.ChapterReviewQuestions.ToArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Generated_review_save_failure_retries_only_the_save_and_duplicate_retries_are_idempotent()
    {
        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection)
            .AddInterceptors(new FailQuestionInsertThreeTimesInterceptor()).Options;
        await using var db = new MarginDbContext(failingOptions);
        var ai = new DeterministicTestAiClient();
        var service = new ChapterReviewService(db, ai, TimeProvider.System);

        var failed = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var reopened = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal("review_save_failed", failed!.GenerationFailureCode);
        Assert.NotNull(failed.GenerationRecoveryToken);
        Assert.Equal(failed.Id, reopened!.Id);
        Assert.Equal(1, ai.Calls);
        await Assert.ThrowsAsync<ArgumentException>(() => service.RetryGenerationSaveAsync(Guid.NewGuid(), bookId, failed.Id, failed.GenerationRecoveryToken!, TestContext.Current.CancellationToken));
        var saved = await service.RetryGenerationSaveAsync(owner, bookId, failed.Id, failed.GenerationRecoveryToken!, TestContext.Current.CancellationToken);
        var duplicate = await service.RetryGenerationSaveAsync(owner, bookId, failed.Id, failed.GenerationRecoveryToken!, TestContext.Current.CancellationToken);
        Assert.Equal("ready", saved!.GenerationStatus);
        Assert.Equal(saved.Id, duplicate!.Id);
        Assert.Equal(3, saved.Questions.Count);
        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Save_recovery_rejects_a_stale_attempt()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero));
        var protection = new EphemeralDataProtectionProvider();
        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection)
            .AddInterceptors(new FailQuestionInsertThreeTimesInterceptor()).Options;
        await using var db = new MarginDbContext(failingOptions);
        var ai = new DeterministicTestAiClient();
        var service = new ChapterReviewService(db, ai, protection, Options.Create(new AiOptions { SaveRecoveryMinutes = 5 }), clock, NullLogger<ChapterReviewService>.Instance);
        var failed = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);
        var token = failed!.GenerationRecoveryToken!;

        await using (var mutate = new MarginDbContext(options))
        {
            var row = await mutate.ChapterReviews.SingleAsync(x => x.Id == failed.Id, TestContext.Current.CancellationToken);
            row.GenerationAttemptId = Guid.NewGuid();
            await mutate.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        await Assert.ThrowsAsync<ArgumentException>(() => service.RetryGenerationSaveAsync(owner, bookId, failed.Id, token, TestContext.Current.CancellationToken));

        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Save_recovery_rejects_an_expired_payload_without_calling_AI()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero));
        var protection = new EphemeralDataProtectionProvider();
        var failingOptions = new DbContextOptionsBuilder<MarginDbContext>().UseSqlite(connection)
            .AddInterceptors(new FailQuestionInsertThreeTimesInterceptor()).Options;
        await using var db = new MarginDbContext(failingOptions);
        var ai = new DeterministicTestAiClient();
        var service = new ChapterReviewService(db, ai, protection, Options.Create(new AiOptions { SaveRecoveryMinutes = 5 }), clock, NullLogger<ChapterReviewService>.Instance);
        var failed = await service.StartAsync(owner, bookId, chapterId, Guid.NewGuid(), TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromMinutes(6));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RetryGenerationSaveAsync(owner, bookId, failed!.Id, failed.GenerationRecoveryToken!, TestContext.Current.CancellationToken));
        Assert.Equal(1, ai.Calls);
    }

    private sealed class FailingReviewAiClient(string code) : IAiClient
    {
        public int Calls { get; private set; }
        public bool IsConfigured => true;
        public string ProviderLabel => "test";
        public string Model => "test";
        public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            Calls++;
            throw new AiProviderException(code, "provider rejected secret body");
        }
    }

    private sealed class InvalidBatchAiClient(string mode) : IAiClient
    {
        private readonly DeterministicTestAiClient inner = new();
        public int BatchCalls { get; private set; }
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            var raw = await inner.CompleteStructuredAsync(operation, input, cancellationToken);
            if (operation != "chapter_review_assessment_batch") return raw;
            BatchCalls++;
            if (mode == "null_content") return "null";
            if (mode == "missing_results") return "{}";
            using var document = JsonDocument.Parse(raw);
            List<object?> results = document.RootElement.GetProperty("results").EnumerateArray()
                .Select<JsonElement, object?>(x => JsonSerializer.Deserialize<Dictionary<string, object?>>(x.GetRawText())!).ToList();
            if (mode == "null_result") results[0] = null;
            if (mode == "missing") results.RemoveAt(0);
            else if (mode == "duplicate") results[1] = results[0];
            else if (mode == "blank_item_id") ((Dictionary<string, object?>)results[0]!)!["itemId"] = " ";
            else if (mode == "unexpected")
            {
                var changed = (Dictionary<string, object?>)results[0]!;
                changed["itemId"] = Guid.NewGuid().ToString("N");
            }
            return JsonSerializer.Serialize(new { results });
        }
    }

    private sealed class BatchFailureAiClient : IAiClient
    {
        private readonly DeterministicTestAiClient inner = new();
        public int BatchCalls { get; private set; }
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";
        public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            if (operation == "chapter_review_assessment_batch") { BatchCalls++; throw new AiProviderException("ai_timeout", "Timed out.", true); }
            return inner.CompleteStructuredAsync(operation, input, cancellationToken);
        }
    }

    private sealed class BatchIncompleteAiClient : IAiClient
    {
        private readonly DeterministicTestAiClient inner = new();
        public int BatchCalls { get; private set; }
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";
        public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            if (operation == "chapter_review_assessment_batch")
            {
                BatchCalls++;
                throw new AiProviderException("ai_incomplete_output", "The provider exhausted its bounded completion budget.");
            }
            return inner.CompleteStructuredAsync(operation, input, cancellationToken);
        }
    }

    private sealed class InvalidWritingCorrectionAiClient(string category) : IAiClient
    {
        private readonly DeterministicTestAiClient inner = new();
        public int BatchCalls { get; private set; }
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            var raw = await inner.CompleteStructuredAsync(operation, input, cancellationToken);
            if (operation != "chapter_review_assessment_batch") return raw;
            BatchCalls++;
            using var document = JsonDocument.Parse(raw);
            var results = document.RootElement.GetProperty("results").EnumerateArray()
                .Select(x => JsonSerializer.Deserialize<Dictionary<string, object?>>(x.GetRawText())!).ToArray();
            results[0][category == "grammar" ? "grammarCorrections" : "spellingCorrections"] = new[] { new { original = "not in the submitted answer", correction = "replacement", explanation = "A test correction.", startOffset = 0, endOffset = 27 } };
            return JsonSerializer.Serialize(new { results });
        }
    }

    private sealed class OptionalWritingFeedbackAiClient(string mode) : IAiClient
    {
        private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
        private readonly DeterministicTestAiClient inner = new();
        public int BatchCalls { get; private set; }
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            var raw = await inner.CompleteStructuredAsync(operation, input, cancellationToken);
            if (operation != "chapter_review_assessment_batch") return raw;
            BatchCalls++;
            var output = JsonSerializer.Deserialize<ChapterReviewBatchAssessmentOutput>(raw, WebJson)!;
            var results = output.Results.ToArray();
            results[0] = mode switch
            {
                "missing_grammar" => results[0] with { GrammarFeedback = null! },
                "null_grammar" => results[0] with { GrammarFeedback = null! },
                "empty_grammar" => results[0] with { GrammarFeedback = " " },
                "no_errors" => results[0] with { GrammarFeedback = "No grammar issues found in this response.", SpellingCorrections = [], GrammarCorrections = [], UnclearWordingSuggestions = [] },
                "null_corrections" => results[0] with { SpellingCorrections = null!, GrammarCorrections = null, UnclearWordingSuggestions = null! },
                "mixed_corrections" => results[0] with { SpellingCorrections =
                    [
                        new("Answer", "answer", "Use lowercase when this word continues a sentence.", 0, 6),
                        new("not in answer", "replacement", "This quote is invalid.", 0, 13)
                    ] },
                "invalid_status" => results[0] with { UnderstandingStatus = "mostly_correct" },
                "missing_understanding" => results[0] with { UnderstandingFeedback = " " },
                "invalid_citation" => results[0] with { SourceParagraphIds = [Guid.NewGuid()] },
                "cross_item_citation" => results[0] with { SourceParagraphIds = results[1].SourceParagraphIds },
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            if (mode == "missing_grammar")
            {
                var dictionaries = results.Select(result => JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(result, WebJson), WebJson)!).ToArray();
                dictionaries[0].Remove("grammarFeedback");
                return JsonSerializer.Serialize(new { results = dictionaries }, WebJson);
            }
            return JsonSerializer.Serialize(new ChapterReviewBatchAssessmentOutput(results), WebJson);
        }
    }

    private sealed class MissingOffsetWritingAiClient : IAiClient
    {
        private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
        private readonly DeterministicTestAiClient inner = new();
        public int BatchCalls { get; private set; }
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            var raw = await inner.CompleteStructuredAsync(operation, input, cancellationToken);
            if (operation != "chapter_review_assessment_batch") return raw;
            BatchCalls++;
            var request = Assert.IsType<ChapterReviewBatchAssessmentInput>(input);
            var output = JsonSerializer.Deserialize<ChapterReviewBatchAssessmentOutput>(raw, WebJson)!;
            var results = output.Results.ToArray();
            for (var index = 0; index < results.Length; index++)
            {
                var answer = request.Responses[index].Answer;
                if (answer.Contains("which makes bad habit to do", StringComparison.Ordinal))
                    results[index] = results[index] with
                    {
                        GrammarCorrections =
                        [
                            answer.StartsWith("After rereading", StringComparison.Ordinal)
                                ? new("which makes bad habit to do", "which makes a bad habit easier to do", "Add the article and clarify the relationship.", 0, 27)
                                : new("which makes bad habit to do", "which makes a bad habit easier to do", "Add the article and clarify the relationship.")
                        ]
                    };
                else if (answer.Split("bad habit", StringSplitOptions.None).Length - 1 == 2)
                    results[index] = results[index] with
                    {
                        GrammarCorrections = [new("bad habit", "a revised phrase", "This repeated phrase is intentionally ambiguous in the fixture.")]
                    };
                else if (answer.Contains("cut offs", StringComparison.Ordinal))
                    results[index] = results[index] with
                    {
                        SpellingCorrections = [new("offs", "out", "This overlaps the larger grammar correction.")],
                        GrammarCorrections = [new("cut offs", "cuts out", "Use the correct verb phrase.")]
                    };
            }
            return JsonSerializer.Serialize(new ChapterReviewBatchAssessmentOutput(results), WebJson);
        }
    }

    private sealed class WordingQuoteAiClient(string mode) : IAiClient
    {
        private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
        private readonly DeterministicTestAiClient inner = new();
        public int BatchCalls { get; private set; }
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            var raw = await inner.CompleteStructuredAsync(operation, input, cancellationToken);
            if (operation != "chapter_review_assessment_batch") return raw;
            BatchCalls++;
            var request = Assert.IsType<ChapterReviewBatchAssessmentInput>(input);
            var output = JsonSerializer.Deserialize<ChapterReviewBatchAssessmentOutput>(raw, WebJson)!;
            var results = output.Results.ToArray();
            var original = mode switch
            {
                "exact" => "“Deliberate Practice” —",
                "normalized" => "\"deliberate practice\" -",
                "swapped" => request.Responses[1].Answer,
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            results[0] = results[0] with
            {
                UnclearWordingSuggestions = [new ReviewWordingSuggestion(original, "Clarify how this phrase connects to the section's main idea.")]
            };
            return JsonSerializer.Serialize(new ChapterReviewBatchAssessmentOutput(results), WebJson);
        }
    }

    private sealed class CitationLeakingAiClient(Guid internalParagraphId, Guid legitimateGuid) : IAiClient
    {
        private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
        private readonly DeterministicTestAiClient inner = new();
        public int BatchCalls { get; private set; }
        public int IndividualCalls { get; private set; }
        public int ExplanationCalls { get; private set; }
        public List<ChapterReviewFeedbackExplanationInput> ExplanationInputs { get; } = [];
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";

        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            if (operation == "chapter_review_feedback_explanation")
            {
                ExplanationCalls++;
                ExplanationInputs.Add(Assert.IsType<ChapterReviewFeedbackExplanationInput>(input));
                return JsonSerializer.Serialize(new
                {
                    explanation = $"The missing connection is clearer here [{internalParagraphId}]. Reference code {legitimateGuid} remains."
                });
            }

            var raw = await inner.CompleteStructuredAsync(operation, input, cancellationToken);
            if (operation == "chapter_review_assessment")
            {
                IndividualCalls++;
                var individualRequest = Assert.IsType<ChapterReviewAssessmentInput>(input);
                var individualOutput = JsonSerializer.Deserialize<ChapterReviewAssessmentOutput>(raw, WebJson)!;
                return JsonSerializer.Serialize(individualOutput with
                {
                    UnderstandingFeedback = $"You identified the key idea [{internalParagraphId}]. Reference code {legitimateGuid} remains.",
                    GrammarFeedback = $"Grammar is clear ({internalParagraphId}).",
                    SpellingCorrections = individualRequest.Answer.Contains("nonconcious", StringComparison.Ordinal)
                        ? [new ReviewSpellingCorrection("nonconcious", $"nonconscious [{internalParagraphId}]", "Correct spelling.", individualRequest.Answer.IndexOf("nonconcious", StringComparison.Ordinal), individualRequest.Answer.IndexOf("nonconcious", StringComparison.Ordinal) + "nonconcious".Length)]
                        : [],
                    UnclearWordingSuggestions = individualRequest.Answer.Contains("sort of thing", StringComparison.Ordinal)
                        ? [new ReviewWordingSuggestion("sort of thing", $"You may mean a repeated habit or response. [{internalParagraphId}]")]
                        : []
                }, WebJson);
            }
            if (operation != "chapter_review_assessment_batch") return raw;
            BatchCalls++;
            var request = Assert.IsType<ChapterReviewBatchAssessmentInput>(input);
            var output = JsonSerializer.Deserialize<ChapterReviewBatchAssessmentOutput>(raw, WebJson)!;
            var results = output.Results.ToArray();
            var firstAnswer = request.Responses[0].Answer;
            results[0] = results[0] with
            {
                UnderstandingFeedback = $"You identified the key idea [{internalParagraphId}]. Reference code {legitimateGuid} remains.",
                GrammarFeedback = $"Grammar is clear ({internalParagraphId}).",
                SpellingCorrections = firstAnswer.Contains("nonconcious", StringComparison.Ordinal)
                    ? [new ReviewSpellingCorrection("nonconcious", $"nonconscious [{internalParagraphId}]", "Correct spelling.", firstAnswer.IndexOf("nonconcious", StringComparison.Ordinal), firstAnswer.IndexOf("nonconcious", StringComparison.Ordinal) + "nonconcious".Length)]
                    : [],
                UnclearWordingSuggestions = firstAnswer.Contains("sort of thing", StringComparison.Ordinal)
                    ? [new ReviewWordingSuggestion("sort of thing", $"You may mean a repeated habit or response. [{internalParagraphId}]")]
                    : []
            };
            return JsonSerializer.Serialize(new ChapterReviewBatchAssessmentOutput(results), WebJson);
        }
    }

    private sealed class ExplanationFailureAiClient : IAiClient
    {
        private readonly DeterministicTestAiClient inner = new();
        public int ExplanationCalls { get; private set; }
        public bool IsConfigured => true; public string ProviderLabel => "test"; public string Model => "test";
        public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            if (operation == "chapter_review_feedback_explanation") { ExplanationCalls++; throw new AiProviderException("provider_error", "Rejected."); }
            return inner.CompleteStructuredAsync(operation, input, cancellationToken);
        }
    }

    private sealed class FailSelectedAssessmentAiClient : IAiClient
    {
        private readonly DeterministicTestAiClient inner = new();
        public int Calls { get; private set; }
        public bool IsConfigured => true;
        public string ProviderLabel => "test";
        public string Model => "test";
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            Calls++;
            if (operation == "chapter_review_assessment"
                && JsonSerializer.Serialize(input).Contains("fixture:fail", StringComparison.Ordinal))
                throw new AiProviderException("ai_provider_error", "Isolated provider failure.");
            return await inner.CompleteStructuredAsync(operation, input, cancellationToken);
        }
    }

    private sealed class InvalidReviewAiClient : IAiClient
    {
        public int Calls { get; private set; }
        public bool IsConfigured => true;
        public string ProviderLabel => "test";
        public string Model => "test";
        public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult("{\"questions\":[]}");
        }
    }

    private string InvalidGeneration(string scenario)
    {
        if (scenario == "invalid_json") return "{";
        var questions = Enumerable.Range(1, 3).Select(index => new ProviderQuestionFixture(
            $"SENSITIVE_GENERATED_TEXT question {index}", $"Guide {index}", [$"p{index}"])).ToArray();
        var output = new ProviderGenerationFixture(questions, "Summarise the section.", "Include the central idea.");
        output = scenario switch
        {
            "wrong_question_count" => output with { Questions = questions.Take(2).ToArray() },
            "empty_question_prompt" => output with { Questions = [questions[0] with { Prompt = " " }, questions[1], questions[2]] },
            "empty_answer_guide" => output with { Questions = [questions[0] with { AnswerGuide = " " }, questions[1], questions[2]] },
            "missing_source_paragraph_ids" => output with { Questions = [questions[0] with { SourceParagraphIds = [] }, questions[1], questions[2]] },
            "unknown_source_paragraph_id" => output with { Questions = [questions[0] with { SourceParagraphIds = ["p4"] }, questions[1], questions[2]] },
            "malformed_source_paragraph_id" => output with { Questions = [questions[0] with { SourceParagraphIds = [paragraphIds[0].ToString()] }, questions[1], questions[2]] },
            "empty_summary_prompt" => output with { SummaryPrompt = " " },
            "empty_summary_guide" => output with { SummaryGuide = " " },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        return JsonSerializer.Serialize(output);
    }

    private sealed record ProviderGenerationFixture(
        IReadOnlyList<ProviderQuestionFixture> Questions, string SummaryPrompt, string SummaryGuide);
    private sealed record ProviderQuestionFixture(
        string Prompt, string AnswerGuide, IReadOnlyList<string> SourceParagraphIds);

    private sealed class CapturingSourceReferenceAiClient(string? returnedReference = null) : IAiClient
    {
        public int Calls { get; private set; }
        public bool IsConfigured => true;
        public string ProviderLabel => "test";
        public string Model => "test";
        public string SerializedInput { get; private set; } = "";
        public string[] SuppliedReferences { get; private set; } = [];

        public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            Calls++;
            SerializedInput = JsonSerializer.Serialize(input);
            var inputJson = JsonSerializer.SerializeToElement(input, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            SuppliedReferences = inputJson.GetProperty("paragraphs").EnumerateArray()
                .Select(paragraph => paragraph.GetProperty("id").GetString()!).ToArray();
            var questions = SuppliedReferences.Take(3).Select((reference, index) => new ProviderQuestionFixture(
                $"Question {index + 1}", $"Guide {index + 1}", [index == 0 && returnedReference is not null ? returnedReference : reference])).ToArray();
            return Task.FromResult(JsonSerializer.Serialize(new ProviderGenerationFixture(
                questions, "Summarise the section.", "Include the central idea.")));
        }
    }

    private sealed class StaticReviewAiClient(string output) : IAiClient
    {
        public int Calls { get; private set; }
        public bool IsConfigured => true;
        public string ProviderLabel => "test";
        public string Model => "test";
        public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(output);
        }
    }

    private sealed class BlockingReviewAiClient : IAiClient
    {
        private readonly DeterministicTestAiClient inner = new();
        public TaskCompletionSource<bool> AssessmentStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int AssessmentCalls { get; private set; }
        public bool IsConfigured => true;
        public string ProviderLabel => "test";
        public string Model => "test";
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            if (operation == "chapter_review_assessment")
            {
                AssessmentCalls++;
                AssessmentStarted.TrySetResult(true);
                await Release.Task.WaitAsync(cancellationToken);
            }
            return await inner.CompleteStructuredAsync(operation, input, cancellationToken);
        }
    }

    private sealed class FailAnswerInsertOnceInterceptor : DbCommandInterceptor
    {
        private int remaining = 1;
        private void MaybeFail(DbCommand command)
        {
            if (remaining > 0 && command.CommandText.Contains("INSERT INTO \"ChapterReviewAnswers\"", StringComparison.OrdinalIgnoreCase))
            {
                remaining--;
                throw new TransientSaveException();
            }
        }
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        { MaybeFail(command); return result; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) => new(ReaderExecuting(command, eventData, result));
    }

    private sealed class FailAnswerInsertInterceptor(int failures) : DbCommandInterceptor
    {
        private int remaining = failures;
        private void MaybeFail(DbCommand command)
        {
            if (remaining > 0 && command.CommandText.Contains("INSERT INTO \"ChapterReviewAnswers\"", StringComparison.OrdinalIgnoreCase))
            { remaining--; throw new TransientSaveException(); }
        }
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        { MaybeFail(command); return result; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) => new(ReaderExecuting(command, eventData, result));
    }

    private sealed class FailQuestionInsertThreeTimesInterceptor : DbCommandInterceptor
    {
        private int remaining = 3;
        private void MaybeFail(DbCommand command)
        {
            if (remaining > 0 && command.CommandText.Contains("INSERT INTO \"ChapterReviewQuestions\"", StringComparison.OrdinalIgnoreCase))
            {
                remaining--;
                throw new TransientSaveException();
            }
        }
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        { MaybeFail(command); return result; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) => new(ReaderExecuting(command, eventData, result));
    }

    private sealed class TransientSaveException : DbException;

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan duration) => current = current.Add(duration);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    public void Dispose() => connection.Dispose();
}

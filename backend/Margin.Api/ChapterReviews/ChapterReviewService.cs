using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Margin.Api.Ai;
using Margin.Api.Books;
using Margin.Api.Configuration;
using Margin.Api.Data;
using Margin.Api.Domain;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Margin.Api.ChapterReviews;

public sealed record ChapterReviewGenerationInput(string SectionTitle, IReadOnlyList<ReviewParagraph> Paragraphs, string Coverage);
public sealed record ReviewParagraph(string Id, int Page, string Text);
public sealed record ChapterReviewGenerationOutput(IReadOnlyList<GeneratedReviewQuestion> Questions, string SummaryPrompt, string SummaryGuide);
public sealed record GeneratedReviewQuestion(string Prompt, string AnswerGuide, IReadOnlyList<Guid> SourceParagraphIds);
public sealed record ChapterReviewAssessmentInput(string Kind, string Prompt, string SourceText, string Answer, string AnswerGuide, IReadOnlyList<Guid> SourceParagraphIds);
public sealed record ReviewSpellingCorrection(string Original, string Correction, string? Explanation = null, int? StartOffset = null, int? EndOffset = null);
public sealed record ReviewGrammarCorrection(string Original, string Correction, string? Explanation = null, int? StartOffset = null, int? EndOffset = null);
public sealed record ReviewWordingSuggestion(string Original, string Suggestion);
public sealed record ReviewWritingCorrections(IReadOnlyList<ReviewSpellingCorrection> Spelling, IReadOnlyList<ReviewWordingSuggestion> UnclearWording,
    IReadOnlyList<ReviewGrammarCorrection>? Grammar = null, string Availability = "available", bool GrammarFeedbackAvailable = true);
public sealed record ChapterReviewAssessmentOutput(string UnderstandingStatus, string UnderstandingFeedback, string GrammarFeedback,
    IReadOnlyList<ReviewSpellingCorrection> SpellingCorrections, IReadOnlyList<ReviewWordingSuggestion> UnclearWordingSuggestions,
    IReadOnlyList<Guid> SourceParagraphIds, IReadOnlyList<ReviewGrammarCorrection>? GrammarCorrections = null,
    string WritingFeedbackAvailability = "available", bool GrammarFeedbackAvailable = true);
public sealed record ChapterReviewBatchAssessmentInput(IReadOnlyList<ChapterReviewBatchAssessmentItem> Responses);
public sealed record ChapterReviewBatchAssessmentItem(string ItemId, string Kind, string Prompt, string SourceText, string Answer, string AnswerGuide, IReadOnlyList<Guid> SourceParagraphIds);
public sealed record ChapterReviewBatchAssessmentOutput(IReadOnlyList<ChapterReviewBatchAssessmentResult> Results);
public sealed record ChapterReviewBatchAssessmentResult(string ItemId, string UnderstandingStatus, string UnderstandingFeedback, string GrammarFeedback,
    IReadOnlyList<ReviewSpellingCorrection> SpellingCorrections, IReadOnlyList<ReviewWordingSuggestion> UnclearWordingSuggestions,
    IReadOnlyList<Guid> SourceParagraphIds, IReadOnlyList<ReviewGrammarCorrection>? GrammarCorrections = null,
    string WritingFeedbackAvailability = "available", bool GrammarFeedbackAvailable = true);
public sealed record ChapterReviewFeedbackExplanationInput(string Kind, string Prompt, string Answer, string UnderstandingStatus,
    string UnderstandingFeedback, string GrammarFeedback, ReviewWritingCorrections? WritingCorrections, string SourceText);
public sealed record ChapterReviewFeedbackExplanationOutput(string Explanation);

public sealed class ChapterReviewTooLargeException : Exception
{
    public ChapterReviewTooLargeException() : base("This section is too large for one review request. Split it into smaller reading sections to review it without losing source coverage.") { }
}

public sealed class ReviewAssessmentValidationException(string reason) : Exception("Review feedback returned invalid content.")
{
    public string Reason { get; } = reason;
}

public sealed class ChapterReviewService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex GuidToken = new(@"(?<![0-9A-Fa-f])(?:\[\s*|\(\s*)?(?<id>[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})(?:\s*\]|\s*\))?(?![0-9A-Fa-f])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EmptyCitationContainer = new(@"\[\s*(?:[,;·]\s*)*\]|\(\s*(?:[,;·]\s*)*\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SpaceBeforePunctuation = new(@"\s+([,.;:!?])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RepeatedWhitespace = new(@"[ \t]{2,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly MarginDbContext db;
    private readonly IAiClient ai;
    private readonly TimeProvider clock;
    private readonly ILogger<ChapterReviewService> logger;
    private readonly IDataProtector recoveryProtector;
    private readonly IDataProtector batchRecoveryProtector;
    private readonly AiOptions options;

    public ChapterReviewService(MarginDbContext db, IAiClient ai, IDataProtectionProvider protection,
        IOptions<AiOptions> configured, TimeProvider clock, ILogger<ChapterReviewService> logger)
    {
        this.db = db; this.ai = ai; this.clock = clock; this.logger = logger; options = configured.Value;
        recoveryProtector = protection.CreateProtector("Margin.ChapterReview.GenerationSaveRecovery.v1");
        batchRecoveryProtector = protection.CreateProtector("Margin.ChapterReview.BatchAssessmentSaveRecovery.v1");
    }

    public ChapterReviewService(MarginDbContext db, IAiClient ai, TimeProvider clock)
        : this(db, ai, new EphemeralDataProtectionProvider(), Options.Create(new AiOptions()), clock,
            NullLogger<ChapterReviewService>.Instance) { }

    public async Task<ChapterReviewDto?> StartAsync(Guid ownerId, Guid bookId, Guid chapterId, Guid requestId, CancellationToken ct)
    {
        var source = await LoadSourceAsync(ownerId, bookId, chapterId, ct);
        if (source is null) return null;
        var (book, chapter, paragraphs) = source.Value;
        if (paragraphs.Sum(x => x.Text.Length) > 120_000) throw new ChapterReviewTooLargeException();
        var fingerprint = Fingerprint(chapter, paragraphs);
        var existing = await Query().SingleOrDefaultAsync(x => x.OwnerId == ownerId && x.BookId == bookId && x.ContentFingerprint == fingerprint, ct);
        if (existing is not null)
        {
            if (existing.GenerationStatus == ChapterReviewGenerationStatus.Pending && existing.GenerationAttemptId == requestId)
                return Map(existing, paragraphs);
            return Map(existing, paragraphs);
        }

        var now = clock.GetUtcNow();
        var review = new ChapterReview
        {
            Id = requestId, OwnerId = ownerId, BookId = bookId, ChapterSnapshotId = chapter.Id,
            StartParagraphId = paragraphs[0].Id, EndParagraphId = paragraphs[^1].Id,
            StartReadingOrder = chapter.StartReadingOrder, EndReadingOrder = chapter.EndReadingOrder,
            SectionTitle = chapter.Title,
            ContentFingerprint = fingerprint, Status = ChapterReviewStatus.InProgress,
            GenerationStatus = ChapterReviewGenerationStatus.Pending, GenerationAttemptId = requestId,
            SummaryPrompt = "Summarise the key ideas in this section in your own words.", SummaryGuide = "",
            CreatedAt = now, UpdatedAt = now
        };
        db.ChapterReviews.Add(review);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var raced = await Query().SingleOrDefaultAsync(x => x.OwnerId == ownerId && x.BookId == bookId && x.ContentFingerprint == fingerprint, ct);
            if (raced is null) throw;
            return Map(raced, paragraphs);
        }

        try
        {
            var sourceReferences = paragraphs
                .Select((paragraph, index) => new SourceReference($"p{index + 1}", paragraph))
                .ToArray();
            var input = new ChapterReviewGenerationInput(chapter.Title,
                sourceReferences.Select(x => new ReviewParagraph(x.Label, x.Paragraph.PageNumber, x.Paragraph.Text)).ToArray(),
                "Use every supplied paragraph as source coverage; never silently omit later text. Cite only the supplied paragraph labels exactly as written.");
            var raw = await ai.CompleteStructuredAsync("chapter_review_generation", input, ct);
            var output = ParseGeneration(raw, sourceReferences.ToDictionary(x => x.Label, x => x.Paragraph.Id, StringComparer.Ordinal));
            return await PersistGenerationAsync(ownerId, bookId, review.Id, requestId, output, paragraphs, ct);
        }
        catch (Exception ex) when (ex is AiProviderException or ReviewGenerationValidationException or InvalidDataException or JsonException)
        {
            var failure = GenerationFailure(ex);
            logger.LogWarning(
                "Chapter review generation failed code={FailureCode} providerCode={ProviderCode} validationReason={ValidationReason} jsonLineNumber={JsonLineNumber} jsonBytePosition={JsonBytePosition}",
                failure.Code, (ex as AiProviderException)?.Code ?? "none", GenerationValidationReason(ex),
                (ex as JsonException)?.LineNumber, (ex as JsonException)?.BytePositionInLine);
            await db.ChapterReviews.Where(x => x.Id == review.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.GenerationStatus, ChapterReviewGenerationStatus.Failed)
                .SetProperty(x => x.GenerationFailureCode, failure.Code)
                .SetProperty(x => x.GenerationFailure, failure.Message)
                .SetProperty(x => x.GenerationRecoveryToken, (string?)null)
                .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
        }
        db.ChangeTracker.Clear();
        return Map(await Query().SingleAsync(x => x.Id == review.Id, ct), paragraphs);
    }

    public async Task<ChapterReviewDto?> GetAsync(Guid ownerId, Guid bookId, Guid reviewId, CancellationToken ct)
    {
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (review is null) return null;
        var paragraphs = await db.Paragraphs.AsNoTracking().Where(x => x.BookId == bookId && x.ReadingOrder >= review.StartReadingOrder && x.ReadingOrder <= review.EndReadingOrder).OrderBy(x => x.ReadingOrder).ToListAsync(ct);
        return Map(review, paragraphs);
    }

    public async Task<ChapterReviewDto?> RetryGenerationAsync(Guid ownerId, Guid bookId, Guid reviewId, Guid requestId, CancellationToken ct)
    {
        var failed = await db.ChapterReviews.SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId && x.GenerationStatus == ChapterReviewGenerationStatus.Failed, ct);
        if (failed is null) return await GetAsync(ownerId, bookId, reviewId, ct);
        if (failed.GenerationFailureCode == "review_save_failed")
            throw new ArgumentException("This review was already generated. Use Retry saving so Margin does not generate it again.");
        var chapterId = failed.ChapterSnapshotId;
        db.ChapterReviews.Remove(failed);
        await db.SaveChangesAsync(ct);
        return await StartAsync(ownerId, bookId, chapterId, requestId, ct);
    }

    public async Task<ChapterReviewDto?> RetryGenerationSaveAsync(Guid ownerId, Guid bookId, Guid reviewId, string token, CancellationToken ct)
    {
        GenerationRecovery payload;
        try { payload = JsonSerializer.Deserialize<GenerationRecovery>(recoveryProtector.Unprotect(token), JsonOptions)!; }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { throw new ArgumentException("The review save-recovery link is invalid or has expired."); }
        if (payload is null || payload.OwnerId != ownerId || payload.BookId != bookId || payload.ReviewId != reviewId || payload.ExpiresAt < clock.GetUtcNow())
            throw new ArgumentException("The review save-recovery link is invalid or has expired.");

        var review = await db.ChapterReviews.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (review is null) return null;
        if (review.GenerationAttemptId != payload.AttemptId)
            throw new ArgumentException("This save-recovery attempt is stale.");
        if (review.GenerationStatus == ChapterReviewGenerationStatus.Ready) return await GetAsync(ownerId, bookId, reviewId, ct);
        if (review.GenerationFailureCode != "review_save_failed" || review.GenerationRecoveryToken != token)
            throw new ArgumentException("This save-recovery attempt is stale.");
        var paragraphs = await ParagraphsForReview(review, ct);
        _ = ValidateGeneration(payload.Output, paragraphs.Select(x => x.Id).ToHashSet());
        return await PersistGenerationAsync(ownerId, bookId, reviewId, payload.AttemptId, payload.Output, paragraphs, ct);
    }

    public async Task<ChapterReviewDto?> SaveQuestionDraftAsync(Guid ownerId, Guid bookId, Guid reviewId, Guid questionId, string text, CancellationToken ct)
    {
        if (text.Length > 6000) throw new ArgumentException("Draft is too long.");
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        var question = review?.Questions.SingleOrDefault(x => x.Id == questionId);
        if (review is null || question is null) return null;
        question.DraftAnswer = text; review.UpdatedAt = clock.GetUtcNow(); await db.SaveChangesAsync(ct);
        return await GetAsync(ownerId, bookId, reviewId, ct);
    }

    public Task<ChapterReviewDto?> SaveSummaryDraftAsync(Guid ownerId, Guid bookId, Guid reviewId, string text, CancellationToken ct)
        => UpdateSummaryDraftAsync(ownerId, bookId, reviewId, text, ct);

    public async Task<ChapterReviewDto?> SubmitQuestionAsync(Guid ownerId, Guid bookId, Guid reviewId, Guid questionId, SubmitReviewAnswerRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 6000) throw new ArgumentException("Answer must be between 1 and 6000 characters.");
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        var question = review?.Questions.SingleOrDefault(x => x.Id == questionId);
        if (review is null || question is null || review.GenerationStatus != ChapterReviewGenerationStatus.Ready) return null;
        var prior = question.Answers.SingleOrDefault(x => x.Id == request.SubmissionId);
        if (prior is not null) return await GetAsync(ownerId, bookId, reviewId, ct);
        var inputHash = InputHash(request.Text);
        if (question.Answers.Any(x => x.Response == request.Text)) return await GetAsync(ownerId, bookId, reviewId, ct);
        var now = clock.GetUtcNow();
        var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ChapterReviewQuestions\" SET \"DraftAnswer\" = {request.Text}, \"AssessmentAttemptId\" = {request.SubmissionId}, \"AssessmentInputHash\" = {inputHash}, \"AssessmentLeaseExpiresAt\" = {now.AddMinutes(3)} WHERE \"Id\" = {questionId} AND (\"AssessmentAttemptId\" IS NULL OR \"AssessmentLeaseExpiresAt\" IS NULL OR \"AssessmentLeaseExpiresAt\" < {now}) AND (\"LastAssessedInputHash\" IS NULL OR \"LastAssessedInputHash\" <> {inputHash})", ct);
        if (reserved == 0) return await GetAsync(ownerId, bookId, reviewId, ct);
        db.ChangeTracker.Clear();
        review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        question = review?.Questions.SingleOrDefault(x => x.Id == questionId);
        if (review is null || question is null) return null;
        var paragraphs = await ParagraphsForReview(review, ct);
        var source = string.Join("\n", paragraphs.Where(x => ReadIds(question.SourceParagraphIdsJson).Contains(x.Id)).Select(x => x.Text));
        var questionSourceIds = ReadIds(question.SourceParagraphIdsJson);
        try
        {
            var assessment = NormalizeAssessment(ParseAssessment(await ai.CompleteStructuredAsync("chapter_review_assessment",
                new ChapterReviewAssessmentInput("question", question.Prompt, source, request.Text, question.AnswerGuide, questionSourceIds.ToArray()), ct), questionSourceIds), request.Text, question.Prompt, question.AnswerGuide);
            if (question.AssessmentAttemptId != request.SubmissionId) return await GetAsync(ownerId, bookId, reviewId, ct);
            var answer = new ChapterReviewAnswer { Id = request.SubmissionId, QuestionId = question.Id, Revision = question.Answers.Count == 0 ? 0 : question.Answers.Max(x => x.Revision) + 1,
                Response = request.Text, UnderstandingStatus = ToAnswerStatus(assessment.UnderstandingStatus),
                UnderstandingFeedback = assessment.UnderstandingFeedback, GrammarFeedback = assessment.GrammarFeedback,
                WritingCorrectionsJson = SerializeWritingCorrections(assessment),
                SourceParagraphIdsJson = JsonSerializer.Serialize(assessment.SourceParagraphIds, JsonOptions), CreatedAt = clock.GetUtcNow() };
            db.ChapterReviewAnswers.Add(answer); question.DraftAnswer = null; question.LastAssessedInputHash = inputHash; question.AssessmentAttemptId = null; question.AssessmentInputHash = null; question.AssessmentLeaseExpiresAt = null; review.UpdatedAt = clock.GetUtcNow();
            await SaveChangesWithRetryAsync(ct); await UpdateStatusAsync(review, ct);
            return await GetAsync(ownerId, bookId, reviewId, ct);
        }
        catch
        {
            await db.ChapterReviewQuestions.Where(x => x.Id == questionId && x.AssessmentAttemptId == request.SubmissionId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.AssessmentAttemptId, (Guid?)null).SetProperty(x => x.AssessmentInputHash, (string?)null).SetProperty(x => x.AssessmentLeaseExpiresAt, (DateTimeOffset?)null), CancellationToken.None);
            throw;
        }
    }

    public async Task<ChapterReviewDto?> SubmitSummaryAsync(Guid ownerId, Guid bookId, Guid reviewId, SubmitReviewAnswerRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 6000) throw new ArgumentException("Summary must be between 1 and 6000 characters.");
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (review is null || review.GenerationStatus != ChapterReviewGenerationStatus.Ready) return null;
        if (review.SummaryAttempts.Any(x => x.Id == request.SubmissionId)) return await GetAsync(ownerId, bookId, reviewId, ct);
        var inputHash = InputHash(request.Text);
        if (review.SummaryAttempts.Any(x => x.Response == request.Text)) return await GetAsync(ownerId, bookId, reviewId, ct);
        var now = clock.GetUtcNow();
        var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ChapterReviews\" SET \"SummaryDraft\" = {request.Text}, \"SummaryAssessmentAttemptId\" = {request.SubmissionId}, \"SummaryAssessmentInputHash\" = {inputHash}, \"SummaryAssessmentLeaseExpiresAt\" = {now.AddMinutes(3)} WHERE \"Id\" = {reviewId} AND (\"SummaryAssessmentAttemptId\" IS NULL OR \"SummaryAssessmentLeaseExpiresAt\" IS NULL OR \"SummaryAssessmentLeaseExpiresAt\" < {now}) AND (\"LastSummaryAssessedInputHash\" IS NULL OR \"LastSummaryAssessedInputHash\" <> {inputHash})", ct);
        if (reserved == 0) return await GetAsync(ownerId, bookId, reviewId, ct);
        db.ChangeTracker.Clear();
        review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (review is null) return null;
        var paragraphs = await ParagraphsForReview(review, ct);
        var source = string.Join("\n", paragraphs.Select(x => x.Text));
        try
        {
            var assessment = NormalizeAssessment(ParseAssessment(await ai.CompleteStructuredAsync("chapter_review_assessment",
                new ChapterReviewAssessmentInput("summary", review.SummaryPrompt, source, request.Text, review.SummaryGuide, paragraphs.Select(x => x.Id).ToArray()), ct), paragraphs.Select(x => x.Id).ToHashSet()), request.Text, review.SummaryPrompt, review.SummaryGuide);
            if (review.SummaryAssessmentAttemptId != request.SubmissionId) return await GetAsync(ownerId, bookId, reviewId, ct);
            db.ChapterReviewSummaryAttempts.Add(new ChapterReviewSummaryAttempt { Id = request.SubmissionId, ReviewId = review.Id,
                Revision = review.SummaryAttempts.Count == 0 ? 0 : review.SummaryAttempts.Max(x => x.Revision) + 1, Response = request.Text,
                UnderstandingStatus = ToAnswerStatus(assessment.UnderstandingStatus),
                UnderstandingFeedback = assessment.UnderstandingFeedback, GrammarFeedback = assessment.GrammarFeedback,
                WritingCorrectionsJson = SerializeWritingCorrections(assessment),
                SourceParagraphIdsJson = JsonSerializer.Serialize(assessment.SourceParagraphIds, JsonOptions), CreatedAt = clock.GetUtcNow() });
            review.SummaryDraft = null; review.LastSummaryAssessedInputHash = inputHash; review.SummaryAssessmentAttemptId = null; review.SummaryAssessmentInputHash = null; review.SummaryAssessmentLeaseExpiresAt = null; review.UpdatedAt = clock.GetUtcNow(); await SaveChangesWithRetryAsync(ct); await UpdateStatusAsync(review, ct);
            return await GetAsync(ownerId, bookId, reviewId, ct);
        }
        catch
        {
            await db.ChapterReviews.Where(x => x.Id == reviewId && x.SummaryAssessmentAttemptId == request.SubmissionId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.SummaryAssessmentAttemptId, (Guid?)null).SetProperty(x => x.SummaryAssessmentInputHash, (string?)null).SetProperty(x => x.SummaryAssessmentLeaseExpiresAt, (DateTimeOffset?)null), CancellationToken.None);
            throw;
        }
    }

    public async Task<ChapterReviewDto?> SubmitBatchAsync(Guid ownerId, Guid bookId, Guid reviewId, SubmitReviewBatchRequest request, CancellationToken ct)
    {
        if (request.Responses.Count > 4) throw new ArgumentException("A review submission can contain at most three questions and the summary.");
        if (request.Responses.Any(x => string.IsNullOrWhiteSpace(x.Text) || x.Text.Length > 6000))
            throw new ArgumentException("Write a response for every question and the summary, or enter “I don’t know” when you are unsure.");
        if (request.Responses.Select(x => x.SubmissionId).Distinct().Count() != request.Responses.Count)
            throw new ArgumentException("Each response needs its own stable submission ID.");
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (review is null || review.GenerationStatus != ChapterReviewGenerationStatus.Ready) return null;
        var questionResponses = request.Responses.Where(x => x.Kind == "question").ToArray();
        var summaryResponses = request.Responses.Where(x => x.Kind == "summary").ToArray();
        if (request.Responses.Any(x => x.Kind is not ("question" or "summary"))
            || questionResponses.Any(x => x.QuestionId is null) || questionResponses.Select(x => x.QuestionId).Distinct().Count() != questionResponses.Length
            || summaryResponses.Length > 1 || summaryResponses.Any(x => x.QuestionId is not null)
            || questionResponses.Any(x => !review.Questions.Any(q => q.Id == x.QuestionId)))
            throw new ArgumentException("The submitted questions do not match this review.");
        var initiallyAssessed = review.Questions.All(x => x.Answers.Count > 0) && review.SummaryAttempts.Count > 0;
        if (!initiallyAssessed && (questionResponses.Length != 3 || summaryResponses.Length != 1
            || !questionResponses.Select(x => x.QuestionId!.Value).ToHashSet().SetEquals(review.Questions.Select(x => x.Id))))
            throw new ArgumentException("Answer all three questions and the summary before submitting for review.");
        if (request.Responses.Count == 0) return await GetAsync(ownerId, bookId, reviewId, ct);
        var savedQuestionSubmissions = questionResponses.Select(response => new
        {
            Response = response,
            Saved = review.Questions.Single(x => x.Id == response.QuestionId).Answers.SingleOrDefault(x => x.Id == response.SubmissionId)
        }).ToArray();
        var savedSummarySubmissions = summaryResponses.Select(response => new
        {
            Response = response,
            Saved = review.SummaryAttempts.SingleOrDefault(x => x.Id == response.SubmissionId)
        }).ToArray();
        if (savedQuestionSubmissions.Any(x => x.Saved is not null && x.Saved.Response != x.Response.Text.Trim())
            || savedSummarySubmissions.Any(x => x.Saved is not null && x.Saved.Response != x.Response.Text.Trim()))
            throw new ArgumentException("A submission ID was already used for different review writing.");
        var allSubmissionIdsSaved = savedQuestionSubmissions.All(x => x.Saved is not null)
            && savedSummarySubmissions.All(x => x.Saved is not null);
        if (allSubmissionIdsSaved) return await GetAsync(ownerId, bookId, reviewId, ct);
        foreach (var response in questionResponses)
        {
            var latest = review.Questions.Single(x => x.Id == response.QuestionId).Answers.OrderBy(x => x.Revision).LastOrDefault();
            var unchangedLegacy = response.BaseRevision is null && latest is not null && latest.Response == response.Text.Trim();
            if (response.BaseRevision != latest?.Revision && !unchangedLegacy)
                throw new ArgumentException("This answer changed after the revision draft was opened. Reload the saved review before submitting.");
        }
        var latestSummary = review.SummaryAttempts.OrderBy(x => x.Revision).LastOrDefault();
        var unchangedLegacySummary = summaryResponses.Length == 1 && summaryResponses[0].BaseRevision is null && latestSummary is not null
            && latestSummary.Response == summaryResponses[0].Text.Trim();
        if (summaryResponses.Length == 1 && summaryResponses[0].BaseRevision != latestSummary?.Revision && !unchangedLegacySummary)
            throw new ArgumentException("This summary changed after the revision draft was opened. Reload the saved review before submitting.");
        static bool SameQuestion(ReviewBatchResponseRequest response, ChapterReviewAnswer? latest) => latest is not null && (latest.Id == response.SubmissionId || latest.Response == response.Text.Trim());
        static bool SameSummary(ReviewBatchResponseRequest response, ChapterReviewSummaryAttempt? latest) => latest is not null && (latest.Id == response.SubmissionId || latest.Response == response.Text.Trim());
        var changedResponses = questionResponses.Where(response => !SameQuestion(response, review.Questions.Single(x => x.Id == response.QuestionId).Answers.OrderBy(x => x.Revision).LastOrDefault()))
            .Concat(summaryResponses.Where(response => !SameSummary(response, latestSummary))).ToArray();
        if (changedResponses.Length == 0) return await GetAsync(ownerId, bookId, reviewId, ct);

        var batchHash = InputHash(string.Join("\n", changedResponses.OrderBy(x => x.Kind).ThenBy(x => x.QuestionId)
            .Select(x => $"{x.Kind}:{x.QuestionId}:{x.SubmissionId}:{x.BaseRevision}:{x.Text.Trim()}")));
        var now = clock.GetUtcNow();
        if (review.BatchAssessmentFailureCode == "review_batch_save_failed")
            throw new ArgumentException("Feedback was already generated. Use Retry saving so Margin does not grade these responses again.");
        var lease = now.AddMinutes(Math.Clamp(options.ReservationMinutes, 1, 15));
        var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ChapterReviews\" SET \"BatchAssessmentAttemptId\" = {request.RequestId}, \"BatchAssessmentInputHash\" = {batchHash}, \"BatchAssessmentLeaseExpiresAt\" = {lease}, \"BatchAssessmentFailureCode\" = NULL, \"BatchAssessmentFailureMessage\" = NULL, \"BatchAssessmentRecoveryToken\" = NULL WHERE \"Id\" = {reviewId} AND (\"BatchAssessmentAttemptId\" IS NULL OR \"BatchAssessmentLeaseExpiresAt\" IS NULL OR \"BatchAssessmentLeaseExpiresAt\" < {now})", ct);
        if (reserved == 0) return await GetAsync(ownerId, bookId, reviewId, ct);
        db.ChangeTracker.Clear();
        review = await Query().SingleAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        var paragraphs = await ParagraphsForReview(review, ct);
        var allowed = paragraphs.Select(x => x.Id).ToHashSet();
        var inputs = new List<ChapterReviewBatchAssessmentItem>();
        foreach (var response in changedResponses.Where(x => x.Kind == "question"))
        {
            var question = review.Questions.Single(x => x.Id == response.QuestionId);
            var ids = ReadIds(question.SourceParagraphIdsJson);
            inputs.Add(new(response.SubmissionId.ToString("N"), "question", question.Prompt,
                string.Join("\n", paragraphs.Where(x => ids.Contains(x.Id)).Select(x => x.Text)), response.Text.Trim(), question.AnswerGuide, ids.ToArray()));
        }
        var summaryResponse = changedResponses.SingleOrDefault(x => x.Kind == "summary");
        if (summaryResponse is not null)
            inputs.Add(new(summaryResponse.SubmissionId.ToString("N"), "summary", review.SummaryPrompt,
                string.Join("\n", paragraphs.Select(x => x.Text)), summaryResponse.Text.Trim(), review.SummaryGuide, allowed.ToArray()));
        try
        {
            var raw = await ai.CompleteStructuredAsync("chapter_review_assessment_batch", new ChapterReviewBatchAssessmentInput(inputs), ct);
            var output = JsonSerializer.Deserialize<ChapterReviewBatchAssessmentOutput>(raw, JsonOptions)
                ?? throw new ReviewAssessmentValidationException("missing_content");
            output = ValidateBatchOutput(output, inputs, allowed);
            return await PersistBatchAsync(ownerId, bookId, reviewId, request.RequestId, batchHash, changedResponses, output, ct);
        }
        catch (AiProviderException exception) when (exception.Ambiguous)
        {
            await db.ChapterReviews.Where(x => x.Id == reviewId && x.BatchAssessmentAttemptId == request.RequestId)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.BatchAssessmentFailureCode, "review_batch_outcome_unknown")
                    .SetProperty(y => y.BatchAssessmentFailureMessage, "Margin did not receive a final response from the review provider. Your writing is saved. Wait a moment before choosing an explicit retry.")
                    .SetProperty(y => y.UpdatedAt, clock.GetUtcNow()), CancellationToken.None);
            db.ChangeTracker.Clear();
            return await GetAsync(ownerId, bookId, reviewId, ct);
        }
        catch (Exception exception) when (exception is AiProviderException or ReviewAssessmentValidationException or InvalidDataException or JsonException)
        {
            await db.ChapterReviews.Where(x => x.Id == reviewId && x.BatchAssessmentAttemptId == request.RequestId)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.BatchAssessmentAttemptId, (Guid?)null).SetProperty(y => y.BatchAssessmentInputHash, (string?)null)
                    .SetProperty(y => y.BatchAssessmentLeaseExpiresAt, (DateTimeOffset?)null).SetProperty(y => y.BatchAssessmentFailureCode, (string?)null)
                    .SetProperty(y => y.BatchAssessmentFailureMessage, (string?)null).SetProperty(y => y.BatchAssessmentRecoveryToken, (string?)null), CancellationToken.None);
            throw;
        }
    }

    public async Task<ChapterReviewDto?> RetryBatchSaveAsync(Guid ownerId, Guid bookId, Guid reviewId, string token, CancellationToken ct)
    {
        BatchRecovery payload;
        try { payload = JsonSerializer.Deserialize<BatchRecovery>(batchRecoveryProtector.Unprotect(token), JsonOptions)!; }
        catch { throw new ArgumentException("The feedback save-recovery link is invalid or has expired."); }
        if (payload is null || payload.OwnerId != ownerId || payload.BookId != bookId || payload.ReviewId != reviewId || payload.ExpiresAt < clock.GetUtcNow())
            throw new ArgumentException("The feedback save-recovery link is invalid or has expired.");
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (review is null) return null;
        if (review.BatchAssessmentFailureCode is null && payload.Responses.All(response => response.Kind == "summary"
            ? review.SummaryAttempts.Any(x => x.Id == response.SubmissionId)
            : review.Questions.Single(x => x.Id == response.QuestionId).Answers.Any(x => x.Id == response.SubmissionId))) return await GetAsync(ownerId, bookId, reviewId, ct);
        if (review.BatchAssessmentAttemptId != payload.AttemptId || review.BatchAssessmentInputHash != payload.InputHash
            || review.BatchAssessmentRecoveryToken != token || review.BatchAssessmentFailureCode != "review_batch_save_failed")
            throw new ArgumentException("This feedback save-recovery attempt is stale.");
        return await PersistBatchAsync(ownerId, bookId, reviewId, payload.AttemptId, payload.InputHash, payload.Responses, payload.Output, ct);
    }

    private static ChapterReviewBatchAssessmentOutput ValidateBatchOutput(ChapterReviewBatchAssessmentOutput output, IReadOnlyList<ChapterReviewBatchAssessmentItem> inputs, HashSet<Guid> allowed)
    {
        var expected = inputs.Select(x => x.ItemId).ToHashSet(StringComparer.Ordinal);
        var byId = inputs.ToDictionary(x => x.ItemId, StringComparer.Ordinal);
        if (output.Results is null) throw new ReviewAssessmentValidationException("missing_results");
        if (output.Results.Any(x => x is null)) throw new ReviewAssessmentValidationException("missing_result");
        if (output.Results.Any(x => string.IsNullOrWhiteSpace(x.ItemId)))
            throw new ReviewAssessmentValidationException("missing_item_id");
        var returnedIds = output.Results.Select(x => x.ItemId).ToArray();
        if (returnedIds.Distinct(StringComparer.Ordinal).Count() != returnedIds.Length)
            throw new ReviewAssessmentValidationException("duplicate_item_id");
        if (returnedIds.Any(id => !expected.Contains(id)))
            throw new ReviewAssessmentValidationException("unexpected_item_id");
        if (expected.Any(id => !returnedIds.Contains(id, StringComparer.Ordinal)))
            throw new ReviewAssessmentValidationException("missing_item_id");
        if (inputs.Any(x => x.SourceParagraphIds is null || x.SourceParagraphIds.Count == 0 || x.SourceParagraphIds.Any(id => !allowed.Contains(id))))
            throw new ReviewAssessmentValidationException("invalid_expected_source_paragraph_ids");
        if (output.Results.Any(result => result.SourceParagraphIds is null || result.SourceParagraphIds.Count == 0))
            throw new ReviewAssessmentValidationException("missing_source_paragraph_ids");
        if (output.Results.Any(result => result.SourceParagraphIds.Any(id => !allowed.Contains(id))))
            throw new ReviewAssessmentValidationException("unknown_source_paragraph_id");
        if (output.Results.Any(result => result.SourceParagraphIds.Any(id => !byId[result.ItemId].SourceParagraphIds.Contains(id))))
            throw new ReviewAssessmentValidationException("source_paragraph_id_outside_item");
        output = output with { Results = output.Results.Select(result => SanitizeAssessmentProse(result, allowed)).ToArray() };
        var normalized = new List<ChapterReviewBatchAssessmentResult>(output.Results.Count);
        foreach (var result in output.Results)
        {
            if (result.UnderstandingStatus is not ("understood" or "partially_understood" or "needs_revision"))
                throw new ReviewAssessmentValidationException("invalid_understanding_status");
            if (string.IsNullOrWhiteSpace(result.UnderstandingFeedback) || result.UnderstandingFeedback.Length > 1500)
                throw new ReviewAssessmentValidationException("missing_understanding_feedback");
            var assessment = NormalizeWritingFeedback(new(result.UnderstandingStatus, result.UnderstandingFeedback, result.GrammarFeedback,
                result.SpellingCorrections, result.UnclearWordingSuggestions, result.SourceParagraphIds, result.GrammarCorrections,
                result.WritingFeedbackAvailability, result.GrammarFeedbackAvailable), byId[result.ItemId].Answer);
            normalized.Add(result with
            {
                GrammarFeedback = assessment.GrammarFeedback,
                SpellingCorrections = assessment.SpellingCorrections,
                GrammarCorrections = assessment.GrammarCorrections,
                UnclearWordingSuggestions = assessment.UnclearWordingSuggestions,
                WritingFeedbackAvailability = assessment.WritingFeedbackAvailability,
                GrammarFeedbackAvailable = assessment.GrammarFeedbackAvailable
            });
        }
        return output with { Results = normalized };
    }

    private async Task<ChapterReviewDto> PersistBatchAsync(Guid ownerId, Guid bookId, Guid reviewId, Guid attemptId, string inputHash,
        IReadOnlyList<ReviewBatchResponseRequest> responses, ChapterReviewBatchAssessmentOutput output, CancellationToken ct)
    {
        Exception? last = null;
        for (var save = 0; save < 3; save++)
        {
            try
            {
                db.ChangeTracker.Clear();
                var review = await Query().SingleAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
                if (review.BatchAssessmentAttemptId != attemptId || review.BatchAssessmentInputHash != inputHash)
                    throw new ArgumentException("A newer review submission replaced this result.");
                var paragraphs = await ParagraphsForReview(review, ct);
                var allowed = paragraphs.Select(x => x.Id).ToHashSet();
                var pendingResponses = responses.Where(response => response.Kind == "summary"
                    ? review.SummaryAttempts.OrderBy(x => x.Revision).LastOrDefault()?.Id != response.SubmissionId
                    : review.Questions.Single(x => x.Id == response.QuestionId).Answers.OrderBy(x => x.Revision).LastOrDefault()?.Id != response.SubmissionId).ToArray();
                foreach (var response in pendingResponses)
                {
                    var currentRevision = response.Kind == "summary"
                        ? review.SummaryAttempts.OrderBy(x => x.Revision).LastOrDefault()?.Revision
                        : review.Questions.Single(x => x.Id == response.QuestionId).Answers.OrderBy(x => x.Revision).LastOrDefault()?.Revision;
                    if (currentRevision != response.BaseRevision)
                        throw new ArgumentException("A newer saved response replaced this review submission.");
                }
                var inputs = pendingResponses.Select(response =>
                {
                    var sourceIds = response.Kind == "summary"
                        ? allowed.ToArray()
                        : ReadIds(review.Questions.Single(x => x.Id == response.QuestionId).SourceParagraphIdsJson).ToArray();
                    return new ChapterReviewBatchAssessmentItem(response.SubmissionId.ToString("N"), response.Kind, "", "", response.Text, "", sourceIds);
                }).ToArray();
                output = ValidateBatchOutput(output, inputs, allowed);
                var byId = output.Results.ToDictionary(x => x.ItemId, StringComparer.Ordinal);
                foreach (var response in responses.Where(x => x.Kind == "question"))
                {
                    var question = review.Questions.Single(x => x.Id == response.QuestionId);
                    if (question.Answers.Any(x => x.Id == response.SubmissionId)) continue;
                    if (!byId.TryGetValue(response.SubmissionId.ToString("N"), out var result)) throw new InvalidDataException("Saved feedback did not match this response.");
                    var assessment = NormalizeAssessment(new(result.UnderstandingStatus, result.UnderstandingFeedback, result.GrammarFeedback,
                        result.SpellingCorrections, result.UnclearWordingSuggestions, result.SourceParagraphIds, result.GrammarCorrections,
                        result.WritingFeedbackAvailability, result.GrammarFeedbackAvailable), response.Text, question.Prompt, question.AnswerGuide);
                    db.ChapterReviewAnswers.Add(new() { Id = response.SubmissionId, QuestionId = question.Id, Revision = question.Answers.Count == 0 ? 0 : question.Answers.Max(x => x.Revision) + 1,
                        Response = response.Text.Trim(), UnderstandingStatus = ToAnswerStatus(assessment.UnderstandingStatus), UnderstandingFeedback = assessment.UnderstandingFeedback,
                        GrammarFeedback = assessment.GrammarFeedback, WritingCorrectionsJson = SerializeWritingCorrections(assessment),
                        SourceParagraphIdsJson = JsonSerializer.Serialize(assessment.SourceParagraphIds, JsonOptions), CreatedAt = clock.GetUtcNow() });
                    question.DraftAnswer = null; question.LastAssessedInputHash = InputHash(response.Text);
                }
                var summaryResponse = responses.SingleOrDefault(x => x.Kind == "summary");
                if (summaryResponse is not null && !review.SummaryAttempts.Any(x => x.Id == summaryResponse.SubmissionId))
                {
                    if (!byId.TryGetValue(summaryResponse.SubmissionId.ToString("N"), out var result)) throw new InvalidDataException("Saved feedback did not match the summary.");
                    var assessment = NormalizeAssessment(new(result.UnderstandingStatus, result.UnderstandingFeedback, result.GrammarFeedback,
                        result.SpellingCorrections, result.UnclearWordingSuggestions, result.SourceParagraphIds, result.GrammarCorrections,
                        result.WritingFeedbackAvailability, result.GrammarFeedbackAvailable), summaryResponse.Text, review.SummaryPrompt, review.SummaryGuide);
                    db.ChapterReviewSummaryAttempts.Add(new() { Id = summaryResponse.SubmissionId, ReviewId = review.Id, Revision = review.SummaryAttempts.Count == 0 ? 0 : review.SummaryAttempts.Max(x => x.Revision) + 1,
                        Response = summaryResponse.Text.Trim(), UnderstandingStatus = ToAnswerStatus(assessment.UnderstandingStatus), UnderstandingFeedback = assessment.UnderstandingFeedback,
                        GrammarFeedback = assessment.GrammarFeedback, WritingCorrectionsJson = SerializeWritingCorrections(assessment),
                        SourceParagraphIdsJson = JsonSerializer.Serialize(assessment.SourceParagraphIds, JsonOptions), CreatedAt = clock.GetUtcNow() });
                    review.SummaryDraft = null; review.LastSummaryAssessedInputHash = InputHash(summaryResponse.Text);
                }
                review.BatchAssessmentAttemptId = null; review.BatchAssessmentInputHash = null; review.BatchAssessmentLeaseExpiresAt = null;
                review.BatchAssessmentRecoveryToken = review.BatchAssessmentFailureCode = review.BatchAssessmentFailureMessage = null; review.UpdatedAt = clock.GetUtcNow();
                SetStatus(review);
                await db.SaveChangesAsync(ct);
                return (await GetAsync(ownerId, bookId, reviewId, ct))!;
            }
            catch (ArgumentException) { throw; }
            catch (Exception exception) when (exception is not OperationCanceledException)
            { last = exception; if (save < 2) await Task.Delay(75 * (save + 1), ct); }
        }
        logger.LogWarning(last, "Validated chapter-review feedback could not be saved. review={ReviewId} attempt={AttemptId}", reviewId, attemptId);
        var expires = clock.GetUtcNow().AddMinutes(Math.Clamp(options.SaveRecoveryMinutes, 5, 60));
        var token = batchRecoveryProtector.Protect(JsonSerializer.Serialize(new BatchRecovery(ownerId, bookId, reviewId, attemptId, inputHash, responses, output, expires), JsonOptions));
        db.ChangeTracker.Clear();
        await db.ChapterReviews.Where(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId && x.BatchAssessmentAttemptId == attemptId && x.BatchAssessmentInputHash == inputHash)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.BatchAssessmentFailureCode, "review_batch_save_failed")
                .SetProperty(x => x.BatchAssessmentFailureMessage, "Margin prepared your feedback but could not save it. Retry saving reuses that feedback without another AI call.")
                .SetProperty(x => x.BatchAssessmentRecoveryToken, token).SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
        return (await GetAsync(ownerId, bookId, reviewId, ct))!;
    }

    public async Task<ChapterReviewDto?> ExplainQuestionFeedbackAsync(Guid ownerId, Guid bookId, Guid reviewId, Guid questionId, Guid requestId, CancellationToken ct)
    {
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        var question = review?.Questions.SingleOrDefault(x => x.Id == questionId);
        var answer = question?.Answers.OrderBy(x => x.Revision).LastOrDefault();
        if (review is null || question is null || answer is null) return null;
        var version = FeedbackVersion(answer.Response, answer.UnderstandingStatus, answer.UnderstandingFeedback, answer.GrammarFeedback, answer.WritingCorrectionsJson, answer.SourceParagraphIdsJson);
        if (answer.FeedbackExplanationVersionHash == version && !string.IsNullOrWhiteSpace(answer.FeedbackExplanation)) return await GetAsync(ownerId, bookId, reviewId, ct);
        var now = clock.GetUtcNow();
        var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ChapterReviewAnswers\" SET \"ExplanationAttemptId\" = {requestId}, \"ExplanationInputHash\" = {version}, \"ExplanationLeaseExpiresAt\" = {now.AddMinutes(Math.Clamp(options.ReservationMinutes, 1, 15))} WHERE \"Id\" = {answer.Id} AND (\"ExplanationAttemptId\" IS NULL OR \"ExplanationLeaseExpiresAt\" IS NULL OR \"ExplanationLeaseExpiresAt\" < {now})", ct);
        if (reserved == 0) return await GetAsync(ownerId, bookId, reviewId, ct);
        var paragraphs = await ParagraphsForReview(review, ct); var ids = ReadIds(answer.SourceParagraphIdsJson);
        var internalIds = paragraphs.Select(x => x.Id).ToHashSet();
        try
        {
            var output = ParseExplanation(await ai.CompleteStructuredAsync("chapter_review_feedback_explanation", new ChapterReviewFeedbackExplanationInput(
                "question", question.Prompt, answer.Response, answer.UnderstandingStatus.ToString(),
                SanitizeInternalParagraphIds(answer.UnderstandingFeedback, internalIds), SanitizeInternalParagraphIds(answer.GrammarFeedback, internalIds),
                SanitizeWritingCorrections(ReadWritingCorrections(answer.WritingCorrectionsJson), internalIds),
                string.Join("\n", paragraphs.Where(x => ids.Contains(x.Id)).Select(x => x.Text))), ct), internalIds);
            await db.ChapterReviewAnswers.Where(x => x.Id == answer.Id && x.ExplanationAttemptId == requestId && x.ExplanationInputHash == version)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.FeedbackExplanation, output.Explanation).SetProperty(y => y.FeedbackExplanationVersionHash, version)
                    .SetProperty(y => y.ExplanationAttemptId, (Guid?)null).SetProperty(y => y.ExplanationInputHash, (string?)null).SetProperty(y => y.ExplanationLeaseExpiresAt, (DateTimeOffset?)null), ct);
            db.ChangeTracker.Clear();
            return await GetAsync(ownerId, bookId, reviewId, ct);
        }
        catch { await ReleaseAnswerExplanationAsync(answer.Id, requestId); throw; }
    }

    public async Task<ChapterReviewDto?> ExplainSummaryFeedbackAsync(Guid ownerId, Guid bookId, Guid reviewId, Guid requestId, CancellationToken ct)
    {
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        var answer = review?.SummaryAttempts.OrderBy(x => x.Revision).LastOrDefault();
        if (review is null || answer is null) return null;
        var version = FeedbackVersion(answer.Response, answer.UnderstandingStatus, answer.UnderstandingFeedback, answer.GrammarFeedback, answer.WritingCorrectionsJson, answer.SourceParagraphIdsJson);
        if (answer.FeedbackExplanationVersionHash == version && !string.IsNullOrWhiteSpace(answer.FeedbackExplanation)) return await GetAsync(ownerId, bookId, reviewId, ct);
        var now = clock.GetUtcNow();
        var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ChapterReviewSummaryAttempts\" SET \"ExplanationAttemptId\" = {requestId}, \"ExplanationInputHash\" = {version}, \"ExplanationLeaseExpiresAt\" = {now.AddMinutes(Math.Clamp(options.ReservationMinutes, 1, 15))} WHERE \"Id\" = {answer.Id} AND (\"ExplanationAttemptId\" IS NULL OR \"ExplanationLeaseExpiresAt\" IS NULL OR \"ExplanationLeaseExpiresAt\" < {now})", ct);
        if (reserved == 0) return await GetAsync(ownerId, bookId, reviewId, ct);
        var paragraphs = await ParagraphsForReview(review, ct); var ids = ReadIds(answer.SourceParagraphIdsJson);
        var internalIds = paragraphs.Select(x => x.Id).ToHashSet();
        try
        {
            var output = ParseExplanation(await ai.CompleteStructuredAsync("chapter_review_feedback_explanation", new ChapterReviewFeedbackExplanationInput(
                "summary", review.SummaryPrompt, answer.Response, answer.UnderstandingStatus.ToString(),
                SanitizeInternalParagraphIds(answer.UnderstandingFeedback, internalIds), SanitizeInternalParagraphIds(answer.GrammarFeedback, internalIds),
                SanitizeWritingCorrections(ReadWritingCorrections(answer.WritingCorrectionsJson), internalIds),
                string.Join("\n", paragraphs.Where(x => ids.Contains(x.Id)).Select(x => x.Text))), ct), internalIds);
            await db.ChapterReviewSummaryAttempts.Where(x => x.Id == answer.Id && x.ExplanationAttemptId == requestId && x.ExplanationInputHash == version)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.FeedbackExplanation, output.Explanation).SetProperty(y => y.FeedbackExplanationVersionHash, version)
                    .SetProperty(y => y.ExplanationAttemptId, (Guid?)null).SetProperty(y => y.ExplanationInputHash, (string?)null).SetProperty(y => y.ExplanationLeaseExpiresAt, (DateTimeOffset?)null), ct);
            db.ChangeTracker.Clear();
            return await GetAsync(ownerId, bookId, reviewId, ct);
        }
        catch { await db.ChapterReviewSummaryAttempts.Where(x => x.Id == answer.Id && x.ExplanationAttemptId == requestId).ExecuteUpdateAsync(x => x.SetProperty(y => y.ExplanationAttemptId, (Guid?)null).SetProperty(y => y.ExplanationInputHash, (string?)null).SetProperty(y => y.ExplanationLeaseExpiresAt, (DateTimeOffset?)null), CancellationToken.None); throw; }
    }

    private Task ReleaseAnswerExplanationAsync(Guid id, Guid attemptId) => db.ChapterReviewAnswers.Where(x => x.Id == id && x.ExplanationAttemptId == attemptId)
        .ExecuteUpdateAsync(x => x.SetProperty(y => y.ExplanationAttemptId, (Guid?)null).SetProperty(y => y.ExplanationInputHash, (string?)null).SetProperty(y => y.ExplanationLeaseExpiresAt, (DateTimeOffset?)null), CancellationToken.None);
    private static ChapterReviewFeedbackExplanationOutput ParseExplanation(string raw, IReadOnlySet<Guid> internalIds)
    {
        var output = JsonSerializer.Deserialize<ChapterReviewFeedbackExplanationOutput>(raw, JsonOptions);
        if (output is null || string.IsNullOrWhiteSpace(output.Explanation) || output.Explanation.Length > 3000) throw new InvalidDataException("The feedback explanation returned invalid content.");
        var explanation = SanitizeInternalParagraphIds(output.Explanation, internalIds);
        if (string.IsNullOrWhiteSpace(explanation)) throw new InvalidDataException("The feedback explanation returned invalid content.");
        return output with { Explanation = explanation };
    }
    private static string FeedbackVersion(string response, ChapterReviewAnswerStatus status, string understanding, string grammar, string? corrections, string sources) =>
        InputHash($"{response}\n{status}\n{understanding}\n{grammar}\n{corrections}\n{sources}");

    public async Task<ChapterReviewDto?> ContinueAnywayAsync(Guid ownerId, Guid bookId, Guid reviewId, CancellationToken ct)
    {
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (review is null) return null;
        var answers = review.Questions.All(x => x.Answers.Count > 0) && review.SummaryAttempts.Count > 0;
        if (!answers) throw new ArgumentException("Submit all answers before continuing.");
        review.Status = ChapterReviewStatus.NeedsRevisit;
        review.ProgressionGranted = true;
        review.UpdatedAt = clock.GetUtcNow(); await db.SaveChangesAsync(ct);
        return await GetAsync(ownerId, bookId, reviewId, ct);
    }

    private async Task<ChapterReviewDto?> UpdateSummaryDraftAsync(Guid ownerId, Guid bookId, Guid reviewId, string text, CancellationToken ct)
    {
        if (text.Length > 6000) throw new ArgumentException("Draft is too long.");
        var review = await Query().SingleOrDefaultAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (review is null) return null; review.SummaryDraft = text; review.UpdatedAt = clock.GetUtcNow(); await db.SaveChangesAsync(ct); return await GetAsync(ownerId, bookId, reviewId, ct);
    }

    private async Task UpdateStatusAsync(ChapterReview review, CancellationToken ct)
    {
        SetStatus(review);
        await db.SaveChangesAsync(ct);
    }

    private static void SetStatus(ChapterReview review)
    {
        var complete = review.Questions.All(x => x.Answers.Count > 0) && review.SummaryAttempts.Count > 0;
        if (complete && review.Questions.All(x => x.Answers.OrderBy(a => a.Revision).Last().UnderstandingStatus == ChapterReviewAnswerStatus.Understood)
            && review.SummaryAttempts.OrderBy(x => x.Revision).Last().UnderstandingStatus == ChapterReviewAnswerStatus.Understood)
            review.Status = ChapterReviewStatus.Completed;
        else if (complete) review.Status = ChapterReviewStatus.NeedsRevisit;
    }

    private async Task<ChapterReviewDto> PersistGenerationAsync(Guid ownerId, Guid bookId, Guid reviewId, Guid attemptId,
        ChapterReviewGenerationOutput output, IReadOnlyList<Paragraph> paragraphs, CancellationToken ct)
    {
        Exception? last = null;
        for (var save = 0; save < 3; save++)
        {
            try
            {
                db.ChangeTracker.Clear();
                var review = await Query().SingleAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct);
                if (review.GenerationAttemptId != attemptId)
                    throw new ArgumentException("A newer chapter-review attempt replaced this generated result.");
                if (review.GenerationStatus == ChapterReviewGenerationStatus.Ready) return Map(review, paragraphs);
                if (review.GenerationStatus == ChapterReviewGenerationStatus.Failed && review.GenerationFailureCode != "review_save_failed")
                    throw new ArgumentException("This recovery payload no longer matches the current review attempt.");

                review.SummaryPrompt = output.SummaryPrompt;
                review.SummaryGuide = output.SummaryGuide;
                var generatedQuestions = output.Questions.Select((question, index) => new ChapterReviewQuestion
                    {
                        Id = Guid.NewGuid(), ReviewId = review.Id, Order = index, Prompt = question.Prompt, AnswerGuide = question.AnswerGuide,
                        SourceParagraphIdsJson = JsonSerializer.Serialize(question.SourceParagraphIds, JsonOptions)
                    }).ToArray();
                db.ChapterReviewQuestions.AddRange(generatedQuestions);
                review.GenerationStatus = ChapterReviewGenerationStatus.Ready;
                review.GenerationFailureCode = review.GenerationFailure = review.GenerationRecoveryToken = null;
                review.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                return Map(await Query().SingleAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct), paragraphs);
            }
            catch (ArgumentException) { throw; }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                last = exception;
                if (save < 2) await Task.Delay(75 * (save + 1), ct);
            }
        }

        logger.LogWarning(last, "Validated chapter-review generation could not be saved. review={ReviewId} attempt={AttemptId}", reviewId, attemptId);
        db.ChangeTracker.Clear();
        var expires = clock.GetUtcNow().AddMinutes(Math.Clamp(options.SaveRecoveryMinutes, 5, 60));
        var token = recoveryProtector.Protect(JsonSerializer.Serialize(new GenerationRecovery(ownerId, bookId, reviewId, attemptId, output, expires), JsonOptions));
        await db.ChapterReviews.Where(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId
                && x.GenerationAttemptId == attemptId && x.GenerationStatus != ChapterReviewGenerationStatus.Ready)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.GenerationStatus, ChapterReviewGenerationStatus.Failed)
                .SetProperty(x => x.GenerationFailureCode, "review_save_failed")
                .SetProperty(x => x.GenerationFailure, "Margin prepared this review but could not save it. Retry saving will reuse the prepared questions without calling AI again.")
                .SetProperty(x => x.GenerationRecoveryToken, token)
                .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
        db.ChangeTracker.Clear();
        return Map(await Query().SingleAsync(x => x.Id == reviewId && x.OwnerId == ownerId && x.BookId == bookId, ct), paragraphs);
    }

    private async Task SaveChangesWithRetryAsync(CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                last = exception;
                if (attempt < 2) await Task.Delay(75 * (attempt + 1), ct);
            }
        }
        throw new InvalidOperationException("The AI result was generated but could not be saved.", last);
    }

    private IQueryable<ChapterReview> Query() => db.ChapterReviews.Include(x => x.Questions).ThenInclude(x => x.Answers).Include(x => x.SummaryAttempts);
    private async Task<List<Paragraph>> ParagraphsForReview(ChapterReview review, CancellationToken ct) => await db.Paragraphs.AsNoTracking().Where(x => x.BookId == review.BookId && x.ReadingOrder >= review.StartReadingOrder && x.ReadingOrder <= review.EndReadingOrder).OrderBy(x => x.ReadingOrder).ToListAsync(ct);
    private async Task<(Book Book, Chapter Chapter, List<Paragraph> Paragraphs)?> LoadSourceAsync(Guid ownerId, Guid bookId, Guid chapterId, CancellationToken ct)
    {
        var book = await db.Books.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bookId && x.OwnerId == ownerId && x.ProcessingStatus == ProcessingStatus.Ready, ct);
        var chapter = await db.Chapters.AsNoTracking().SingleOrDefaultAsync(x => x.Id == chapterId && x.BookId == bookId, ct);
        if (book is null || chapter is null || !ChapterProgression.RequiresReview(chapter)) return null;
        var paragraphs = await db.Paragraphs.AsNoTracking().Where(x => x.BookId == bookId && x.ReadingOrder >= chapter.StartReadingOrder && x.ReadingOrder <= chapter.EndReadingOrder).OrderBy(x => x.ReadingOrder).ToListAsync(ct);
        return paragraphs.Count == 0 ? null : (book, chapter, paragraphs);
    }
    private static string Fingerprint(Chapter chapter, IReadOnlyList<Paragraph> paragraphs)
    {
        var text = string.Join("\n", paragraphs.Select(x => $"{x.Id:N}:{x.Text}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{chapter.Id:N}:{text}"))).ToLowerInvariant();
    }
    private static string InputHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static (string Code, string Message) GenerationFailure(Exception exception)
    {
        if (exception is ReviewGenerationValidationException or InvalidDataException or JsonException
            || exception is AiProviderException { Code: "ai_malformed_output" })
            return ("review_invalid_output", "The review provider returned questions Margin could not validate. Your reading is safe; choose Try again when you are ready.");
        return (exception is AiProviderException provider ? provider.Code : null) switch
        {
            "ai_timeout" => ("review_provider_timeout", "Review preparation timed out. The provider may have received the request, so Margin will not retry automatically."),
            "ai_not_configured" => ("review_not_configured", "Chapter review AI is not configured on this server."),
            "ai_daily_cap_reached" => ("review_daily_cap_reached", "The daily AI limit has been reached. Saved reading and drafts remain available; try again after the limit resets."),
            "ai_rate_limited" => ("review_provider_rate_limited", "The review provider is temporarily rate limiting requests. Margin will not retry automatically."),
            "ai_incomplete_output" => ("review_incomplete_output", "The review provider stopped before completing the questions. Margin will not retry automatically."),
            "ai_refused" => ("review_provider_refused", "The review provider declined this request. Margin will not retry automatically."),
            _ => ("review_provider_http_error", "The review provider rejected the request. Ask the server administrator to check the sanitized chapter-review log entry before trying again.")
        };
    }
    private static string GenerationValidationReason(Exception exception) => exception switch
    {
        ReviewGenerationValidationException validation => validation.Reason,
        JsonException => "invalid_json",
        AiProviderException { Code: "ai_malformed_output" } => "provider_envelope_missing_content",
        AiProviderException { Code: "ai_incomplete_output" } => "provider_incomplete_output",
        AiProviderException { Code: "ai_refused" } => "provider_refusal",
        _ => "none"
    };
    private static ChapterReviewGenerationOutput ParseGeneration(string raw, IReadOnlyDictionary<string, Guid> sourceReferences)
    {
        var output = JsonSerializer.Deserialize<ProviderChapterReviewGenerationOutput>(raw, JsonOptions)
            ?? throw new ReviewGenerationValidationException("missing_content");
        if (output.Questions is null) throw new ReviewGenerationValidationException("missing_questions");
        if (output.Questions.Count != 3) throw new ReviewGenerationValidationException("wrong_question_count");
        var questions = new List<GeneratedReviewQuestion>(output.Questions.Count);
        foreach (var question in output.Questions)
        {
            if (question is null) throw new ReviewGenerationValidationException("missing_question");
            if (string.IsNullOrWhiteSpace(question.Prompt)) throw new ReviewGenerationValidationException("empty_question_prompt");
            if (string.IsNullOrWhiteSpace(question.AnswerGuide)) throw new ReviewGenerationValidationException("empty_answer_guide");
            if (question.SourceParagraphIds is null || question.SourceParagraphIds.Count == 0)
                throw new ReviewGenerationValidationException("missing_source_paragraph_ids");

            var paragraphIds = new List<Guid>(question.SourceParagraphIds.Count);
            foreach (var sourceReference in question.SourceParagraphIds)
            {
                if (!IsCanonicalSourceReference(sourceReference))
                    throw new ReviewGenerationValidationException("malformed_source_paragraph_id");
                if (!sourceReferences.TryGetValue(sourceReference, out var paragraphId))
                    throw new ReviewGenerationValidationException("unknown_source_paragraph_id");
                paragraphIds.Add(paragraphId);
            }
            questions.Add(new GeneratedReviewQuestion(question.Prompt, question.AnswerGuide, paragraphIds));
        }
        if (string.IsNullOrWhiteSpace(output.SummaryPrompt)) throw new ReviewGenerationValidationException("empty_summary_prompt");
        if (string.IsNullOrWhiteSpace(output.SummaryGuide)) throw new ReviewGenerationValidationException("empty_summary_guide");
        return new ChapterReviewGenerationOutput(questions, output.SummaryPrompt, output.SummaryGuide);
    }
    private static bool IsCanonicalSourceReference(string? value)
    {
        if (value is null || value.Length < 2 || value[0] != 'p' || value[1] == '0') return false;
        for (var index = 1; index < value.Length; index++)
            if (value[index] is < '0' or > '9') return false;
        return true;
    }
    private static ChapterReviewGenerationOutput ValidateGeneration(ChapterReviewGenerationOutput output, HashSet<Guid> allowed)
    {
        if (output.Questions is null) throw new ReviewGenerationValidationException("missing_questions");
        if (output.Questions.Count != 3) throw new ReviewGenerationValidationException("wrong_question_count");
        foreach (var question in output.Questions)
        {
            if (question is null) throw new ReviewGenerationValidationException("missing_question");
            if (string.IsNullOrWhiteSpace(question.Prompt)) throw new ReviewGenerationValidationException("empty_question_prompt");
            if (string.IsNullOrWhiteSpace(question.AnswerGuide)) throw new ReviewGenerationValidationException("empty_answer_guide");
            if (question.SourceParagraphIds is null || question.SourceParagraphIds.Count == 0)
                throw new ReviewGenerationValidationException("missing_source_paragraph_ids");
            if (question.SourceParagraphIds.Any(id => !allowed.Contains(id)))
                throw new ReviewGenerationValidationException("unknown_source_paragraph_id");
        }
        if (string.IsNullOrWhiteSpace(output.SummaryPrompt)) throw new ReviewGenerationValidationException("empty_summary_prompt");
        if (string.IsNullOrWhiteSpace(output.SummaryGuide)) throw new ReviewGenerationValidationException("empty_summary_guide");
        return output;
    }
    private static ChapterReviewAssessmentOutput ParseAssessment(string raw, HashSet<Guid> allowed)
    {
        var output = JsonSerializer.Deserialize<ChapterReviewAssessmentOutput>(raw, JsonOptions)
            ?? throw new ReviewAssessmentValidationException("missing_content");
        if (output.UnderstandingStatus is not ("understood" or "partially_understood" or "needs_revision"))
            throw new ReviewAssessmentValidationException("invalid_understanding_status");
        if (string.IsNullOrWhiteSpace(output.UnderstandingFeedback) || output.UnderstandingFeedback.Length > 1500)
            throw new ReviewAssessmentValidationException("missing_understanding_feedback");
        if (output.SourceParagraphIds is null || output.SourceParagraphIds.Count == 0)
            throw new ReviewAssessmentValidationException("missing_source_paragraph_ids");
        if (output.SourceParagraphIds.Any(id => !allowed.Contains(id)))
            throw new ReviewAssessmentValidationException("unknown_source_paragraph_id");
        output = SanitizeAssessmentProse(output, allowed);
        if (string.IsNullOrWhiteSpace(output.UnderstandingFeedback) || output.UnderstandingFeedback.Length > 1500)
            throw new ReviewAssessmentValidationException("missing_understanding_feedback");
        return output;
    }
    private static ChapterReviewAnswerStatus ToAnswerStatus(string status) => status switch
    {
        "understood" => ChapterReviewAnswerStatus.Understood,
        "partially_understood" => ChapterReviewAnswerStatus.PartiallyUnderstood,
        _ => ChapterReviewAnswerStatus.NeedsRevision
    };
    private static ChapterReviewAssessmentOutput NormalizeAssessment(ChapterReviewAssessmentOutput assessment, string answer, string prompt, string answerGuide)
    {
        assessment = NormalizeWritingFeedback(assessment, answer);
        var normalizedAnswer = NormalizeWords(answer);
        var normalizedPrompt = NormalizeWords(prompt);
        var explicitUncertainty = normalizedAnswer is "idontknow" or "idonotknow" or "imnotsure" or "iamnotsure" or "notsure" or "noidea";
        var repeatsQuestion = normalizedAnswer.Length > 10 && normalizedAnswer == normalizedPrompt;
        var letters = answer.Where(char.IsLetter).ToArray();
        var onlyToken = answer.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var singleToken = onlyToken.Length == 1 ? onlyToken[0].ToLowerInvariant() : "";
        var keyboardSmash = onlyToken.Length == 1 && (singleToken.Contains("asdf", StringComparison.Ordinal)
            || singleToken.Contains("qwer", StringComparison.Ordinal) || singleToken.Contains("zxcv", StringComparison.Ordinal)
            || singleToken.Contains("hjkl", StringComparison.Ordinal) || letters.Distinct().Count() <= 2);
        var gibberish = letters.Length < 3 || (onlyToken.Length == 1 && letters.Length >= 6
            && (!letters.Any(c => "aeiouyAEIOUY".Contains(c)) || keyboardSmash));
        if (!explicitUncertainty && !repeatsQuestion && !gibberish) return assessment;

        var understanding = explicitUncertainty
            ? $"It’s okay not to know yet. The section’s key idea is: {answerGuide}"
            : repeatsQuestion
                ? $"This repeats the question without explaining the idea. A source-grounded answer should address: {answerGuide}"
                : $"This response does not communicate an answer Margin can assess. A source-grounded answer should address: {answerGuide}";
        var grammar = explicitUncertainty
            ? "Your uncertainty is stated clearly. Understanding is assessed separately from grammar."
            : repeatsQuestion
                ? "The wording is readable, but repeating the question does not demonstrate understanding."
                : "Grammar cannot be assessed from random or uninterpretable text.";
        return assessment with { UnderstandingStatus = "needs_revision", UnderstandingFeedback = understanding, GrammarFeedback = grammar,
            SpellingCorrections = [], GrammarCorrections = [], UnclearWordingSuggestions = [],
            WritingFeedbackAvailability = "available", GrammarFeedbackAvailable = true };
    }
    private static ChapterReviewAssessmentOutput NormalizeWritingFeedback(ChapterReviewAssessmentOutput assessment, string answer)
    {
        // Preserve a prior normalization decision when validated output is checked again during atomic persistence
        // or save-only recovery; removed provider items must not make a partial result look complete later.
        var degraded = assessment.WritingFeedbackAvailability == "partial";
        var grammarAvailable = !string.IsNullOrWhiteSpace(assessment.GrammarFeedback) && assessment.GrammarFeedback.Length <= 1500;
        var grammar = grammarAvailable ? assessment.GrammarFeedback.Trim() : "";
        if (!grammarAvailable) degraded = true;

        var spelling = new List<ReviewSpellingCorrection>();
        if (assessment.SpellingCorrections is null) degraded = true;
        foreach (var correction in (assessment.SpellingCorrections ?? []).Take(12))
        {
            if (correction is null || !ValidCorrection(correction.Original, correction.Correction, correction.Explanation)
                || !answer.Contains(correction.Original, StringComparison.Ordinal)) { degraded = true; continue; }
            spelling.Add(AnchorSpellingOrFallback(correction, answer));
        }
        if ((assessment.SpellingCorrections?.Count ?? 0) > 12) degraded = true;

        var grammarCorrections = new List<ReviewGrammarCorrection>();
        if (assessment.GrammarCorrections is null) degraded = true;
        foreach (var correction in (assessment.GrammarCorrections ?? []).Take(12))
        {
            if (correction is null || !ValidCorrection(correction.Original, correction.Correction, correction.Explanation)
                || !answer.Contains(correction.Original, StringComparison.Ordinal)) { degraded = true; continue; }
            grammarCorrections.Add(AnchorGrammarOrFallback(correction, answer));
        }
        if ((assessment.GrammarCorrections?.Count ?? 0) > 12) degraded = true;

        var wording = new List<ReviewWordingSuggestion>();
        if (assessment.UnclearWordingSuggestions is null) degraded = true;
        foreach (var suggestion in (assessment.UnclearWordingSuggestions ?? []).Take(8))
        {
            if (suggestion is null || string.IsNullOrWhiteSpace(suggestion.Original) || string.IsNullOrWhiteSpace(suggestion.Suggestion)
                || suggestion.Original.Length > 300 || suggestion.Suggestion.Length > 500
                || !answer.Contains(suggestion.Original, StringComparison.Ordinal)) { degraded = true; continue; }
            wording.Add(suggestion);
        }
        if ((assessment.UnclearWordingSuggestions?.Count ?? 0) > 8) degraded = true;

        while (SerializedLength(spelling, wording, grammarCorrections, grammarAvailable) > 3900)
        {
            degraded = true;
            if (wording.Count > 0) wording.RemoveAt(wording.Count - 1);
            else if (grammarCorrections.Count > 0) grammarCorrections.RemoveAt(grammarCorrections.Count - 1);
            else if (spelling.Count > 0) spelling.RemoveAt(spelling.Count - 1);
            else break;
        }
        var hasWritingHelp = spelling.Count > 0 || grammarCorrections.Count > 0 || wording.Count > 0;
        var availability = !grammarAvailable && !hasWritingHelp ? "unavailable" : degraded ? "partial" : "available";
        return assessment with { GrammarFeedback = grammar, SpellingCorrections = spelling, GrammarCorrections = grammarCorrections,
            UnclearWordingSuggestions = wording, WritingFeedbackAvailability = availability, GrammarFeedbackAvailable = grammarAvailable };

        static bool ValidCorrection(string original, string correction, string? explanation) =>
            !string.IsNullOrWhiteSpace(original) && !string.IsNullOrWhiteSpace(correction) && !string.IsNullOrWhiteSpace(explanation)
            && original.Length <= 160 && correction.Length <= 200 && explanation.Length <= 300;
        static int SerializedLength(IReadOnlyList<ReviewSpellingCorrection> spelling, IReadOnlyList<ReviewWordingSuggestion> wording,
            IReadOnlyList<ReviewGrammarCorrection> grammar, bool grammarAvailable) => JsonSerializer.Serialize(
                new ReviewWritingCorrections(spelling, wording, grammar, "partial", grammarAvailable), JsonOptions).Length;
    }
    private static ReviewSpellingCorrection AnchorSpellingOrFallback(ReviewSpellingCorrection correction, string text)
    {
        var anchor = ResolveExactAnchor(text, correction.Original, correction.StartOffset, correction.EndOffset);
        return correction with { StartOffset = anchor?.Start, EndOffset = anchor?.End };
    }
    private static ReviewGrammarCorrection AnchorGrammarOrFallback(ReviewGrammarCorrection correction, string text)
    {
        var anchor = ResolveExactAnchor(text, correction.Original, correction.StartOffset, correction.EndOffset);
        return correction with { StartOffset = anchor?.Start, EndOffset = anchor?.End };
    }
    private static (int Start, int End)? ResolveExactAnchor(string text, string original, int? start, int? end)
    {
        if (HasExactAnchor(text, original, start, end)) return (start!.Value, end!.Value);
        var first = text.IndexOf(original, StringComparison.Ordinal);
        if (first < 0 || text.IndexOf(original, first + 1, StringComparison.Ordinal) >= 0) return null;
        return (first, first + original.Length);
    }
    private static bool HasExactAnchor(string text, string original, int? start, int? end) => start is >= 0 && end > start && end <= text.Length
        && end - start == original.Length && string.Equals(text.Substring(start.Value, original.Length), original, StringComparison.Ordinal);
    private static ReviewWritingCorrections? AnchorStoredWritingCorrections(ReviewWritingCorrections? corrections, string response) => corrections is null ? null : corrections with
    {
        Spelling = (corrections.Spelling ?? []).Select(x => AnchorSpellingOrFallback(x, response)).ToArray(),
        Grammar = (corrections.Grammar ?? []).Select(x => AnchorGrammarOrFallback(x, response)).ToArray()
    };
    private static ChapterReviewAssessmentOutput SanitizeAssessmentProse(ChapterReviewAssessmentOutput assessment, IReadOnlySet<Guid> internalIds) => assessment with
    {
        UnderstandingFeedback = SanitizeInternalParagraphIds(assessment.UnderstandingFeedback, internalIds),
        GrammarFeedback = SanitizeInternalParagraphIds(assessment.GrammarFeedback, internalIds),
        SpellingCorrections = assessment.SpellingCorrections?.Select(x => x is null ? null! : x with { Correction = SanitizeInternalParagraphIds(x.Correction, internalIds), Explanation = SanitizeInternalParagraphIds(x.Explanation ?? "", internalIds) }).ToArray()!,
        GrammarCorrections = assessment.GrammarCorrections?.Select(x => x is null ? null! : x with { Correction = SanitizeInternalParagraphIds(x.Correction, internalIds), Explanation = SanitizeInternalParagraphIds(x.Explanation ?? "", internalIds) }).ToArray(),
        UnclearWordingSuggestions = assessment.UnclearWordingSuggestions?.Select(x => x is null ? null! : x with { Suggestion = SanitizeInternalParagraphIds(x.Suggestion, internalIds) }).ToArray()!
    };
    private static ChapterReviewBatchAssessmentResult SanitizeAssessmentProse(ChapterReviewBatchAssessmentResult assessment, IReadOnlySet<Guid> internalIds) => assessment with
    {
        UnderstandingFeedback = SanitizeInternalParagraphIds(assessment.UnderstandingFeedback, internalIds),
        GrammarFeedback = SanitizeInternalParagraphIds(assessment.GrammarFeedback, internalIds),
        SpellingCorrections = assessment.SpellingCorrections?.Select(x => x is null ? null! : x with { Correction = SanitizeInternalParagraphIds(x.Correction, internalIds), Explanation = SanitizeInternalParagraphIds(x.Explanation ?? "", internalIds) }).ToArray()!,
        GrammarCorrections = assessment.GrammarCorrections?.Select(x => x is null ? null! : x with { Correction = SanitizeInternalParagraphIds(x.Correction, internalIds), Explanation = SanitizeInternalParagraphIds(x.Explanation ?? "", internalIds) }).ToArray(),
        UnclearWordingSuggestions = assessment.UnclearWordingSuggestions?.Select(x => x is null ? null! : x with { Suggestion = SanitizeInternalParagraphIds(x.Suggestion, internalIds) }).ToArray()!
    };
    private static ReviewWritingCorrections? SanitizeWritingCorrections(ReviewWritingCorrections? corrections, IReadOnlySet<Guid> internalIds) => corrections is null ? null : corrections with
    {
        Spelling = (corrections.Spelling ?? []).Where(x => x is not null).Select(x => x with { Correction = SanitizeInternalParagraphIds(x.Correction, internalIds) })
            .Where(x => !string.IsNullOrWhiteSpace(x.Correction)).ToArray(),
        Grammar = (corrections.Grammar ?? []).Where(x => x is not null).Select(x => x with { Correction = SanitizeInternalParagraphIds(x.Correction, internalIds), Explanation = SanitizeInternalParagraphIds(x.Explanation ?? "", internalIds) })
            .Where(x => !string.IsNullOrWhiteSpace(x.Correction)).ToArray(),
        UnclearWording = (corrections.UnclearWording ?? []).Where(x => x is not null).Select(x => x with { Suggestion = SanitizeInternalParagraphIds(x.Suggestion, internalIds) })
            .Where(x => !string.IsNullOrWhiteSpace(x.Suggestion)).ToArray()
    };
    private static string SanitizeInternalParagraphIds(string? value, IReadOnlySet<Guid> internalIds)
    {
        if (string.IsNullOrEmpty(value) || internalIds.Count == 0) return value?.Trim() ?? "";
        var cleaned = GuidToken.Replace(value, match => Guid.TryParse(match.Groups["id"].Value, out var id) && internalIds.Contains(id) ? "" : match.Value);
        cleaned = EmptyCitationContainer.Replace(cleaned, "");
        cleaned = SpaceBeforePunctuation.Replace(cleaned, "$1");
        cleaned = RepeatedWhitespace.Replace(cleaned, " ");
        return cleaned.Trim();
    }
    private static string SerializeWritingCorrections(ChapterReviewAssessmentOutput assessment) =>
        JsonSerializer.Serialize(new ReviewWritingCorrections(assessment.SpellingCorrections, assessment.UnclearWordingSuggestions, assessment.GrammarCorrections,
            assessment.WritingFeedbackAvailability, assessment.GrammarFeedbackAvailable), JsonOptions);
    private static ReviewWritingCorrections? ReadWritingCorrections(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ReviewWritingCorrections>(json, JsonOptions); }
        catch { return null; }
    }
    private static string NormalizeWords(string value) => new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    private static HashSet<Guid> ReadIds(string json) => JsonSerializer.Deserialize<Guid[]>(json, JsonOptions)?.ToHashSet() ?? [];
    private static ChapterReviewDto Map(ChapterReview review, IReadOnlyList<Paragraph> paragraphs)
    {
        var pages = paragraphs.ToDictionary(x => x.Id, x => x.PageNumber);
        static ReviewFeedbackDto Feedback(ChapterReviewAnswerStatus status, string response, string understanding, string grammar, string? correctionsJson, string sourceIds, string? explanation, IReadOnlyDictionary<Guid, int> pages)
        {
            var internalIds = pages.Keys.ToHashSet();
            var storedCorrections = ReadWritingCorrections(correctionsJson);
            var corrections = AnchorStoredWritingCorrections(SanitizeWritingCorrections(storedCorrections, internalIds), response);
            var grammarText = SanitizeInternalParagraphIds(grammar, internalIds);
            var grammarAvailable = (corrections?.GrammarFeedbackAvailable ?? true) && !string.IsNullOrWhiteSpace(grammarText);
            var hasStructuredHelp = (corrections?.Spelling.Count ?? 0) > 0 || (corrections?.Grammar?.Count ?? 0) > 0
                || (corrections?.UnclearWording.Count ?? 0) > 0;
            var lostSanitizedHelp = storedCorrections is not null && corrections is not null
                && ((storedCorrections.Spelling?.Count ?? 0) != corrections.Spelling.Count || (storedCorrections.Grammar?.Count ?? 0) != (corrections.Grammar?.Count ?? 0)
                    || (storedCorrections.UnclearWording?.Count ?? 0) != corrections.UnclearWording.Count);
            var availability = corrections?.Availability is "available" or "partial" or "unavailable" ? corrections.Availability
                : grammarAvailable ? "available" : hasStructuredHelp ? "partial" : "unavailable";
            if (!grammarAvailable) availability = hasStructuredHelp ? "partial" : "unavailable";
            else if (lostSanitizedHelp && availability == "available") availability = "partial";
            var writing = new ReviewWritingFeedbackDto(
                corrections?.Spelling.Select(x => new ReviewCorrectionDto(x.Original, x.Correction, x.Explanation, x.StartOffset, x.EndOffset)).ToArray() ?? [],
                (corrections?.Grammar ?? []).Select(x => new ReviewCorrectionDto(x.Original, x.Correction, x.Explanation, x.StartOffset, x.EndOffset)).ToArray(),
                grammarAvailable ? grammarText : null,
                corrections?.UnclearWording.Select(x => new ReviewWordingSuggestionDto(x.Original, x.Suggestion)).ToArray() ?? [],
                corrections is not null, availability, grammarAvailable);
            return new(status switch { ChapterReviewAnswerStatus.Understood => "understood", ChapterReviewAnswerStatus.PartiallyUnderstood => "partially_understood", _ => "needs_revision" },
                SanitizeInternalParagraphIds(understanding, internalIds), writing,
                ReadIds(sourceIds).Where(pages.ContainsKey).Select(id => pages[id]).Distinct().Order().ToArray(),
                explanation is null ? null : SanitizeInternalParagraphIds(explanation, internalIds));
        }
        var questions = review.Questions.OrderBy(x => x.Order).Select(q => { var a = q.Answers.OrderBy(x => x.Revision).LastOrDefault(); return new ReviewQuestionDto(q.Id, q.Order, q.Prompt, q.DraftAnswer, a?.Response, a?.Revision, a is null ? null : Feedback(a.UnderstandingStatus, a.Response, a.UnderstandingFeedback, a.GrammarFeedback, a.WritingCorrectionsJson, a.SourceParagraphIdsJson, a.FeedbackExplanation, pages)); }).ToArray();
        var summary = review.SummaryAttempts.OrderBy(x => x.Revision).LastOrDefault();
        return new ChapterReviewDto(review.Id, review.BookId, review.ChapterSnapshotId, review.SectionTitle, review.Status.ToString().ToLowerInvariant(), review.GenerationStatus.ToString().ToLowerInvariant(), review.GenerationFailureCode, review.GenerationFailure, review.GenerationRecoveryToken,
            review.BatchAssessmentFailureCode, review.BatchAssessmentFailureMessage, review.BatchAssessmentRecoveryToken, questions,
            new ReviewSummaryDto(review.SummaryPrompt, review.SummaryDraft, summary?.Response, summary?.Revision, summary is null ? null : Feedback(summary.UnderstandingStatus, summary.Response, summary.UnderstandingFeedback, summary.GrammarFeedback, summary.WritingCorrectionsJson, summary.SourceParagraphIdsJson, summary.FeedbackExplanation, pages)),
            review.Status == ChapterReviewStatus.NeedsRevisit || review.Status == ChapterReviewStatus.Completed, review.UpdatedAt);
    }

    private sealed record GenerationRecovery(Guid OwnerId, Guid BookId, Guid ReviewId, Guid AttemptId,
        ChapterReviewGenerationOutput Output, DateTimeOffset ExpiresAt);
    private sealed record BatchRecovery(Guid OwnerId, Guid BookId, Guid ReviewId, Guid AttemptId, string InputHash,
        IReadOnlyList<ReviewBatchResponseRequest> Responses, ChapterReviewBatchAssessmentOutput Output, DateTimeOffset ExpiresAt);
    private sealed record SourceReference(string Label, Paragraph Paragraph);
    private sealed record ProviderChapterReviewGenerationOutput(
        IReadOnlyList<ProviderGeneratedReviewQuestion> Questions, string SummaryPrompt, string SummaryGuide);
    private sealed record ProviderGeneratedReviewQuestion(
        string Prompt, string AnswerGuide, IReadOnlyList<string> SourceParagraphIds);

    private sealed class ReviewGenerationValidationException(string reason) : Exception
    {
        public string Reason { get; } = reason;
    }
}

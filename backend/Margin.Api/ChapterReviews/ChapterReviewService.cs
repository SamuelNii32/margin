using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
public sealed record ChapterReviewAssessmentOutput(string UnderstandingStatus, string UnderstandingFeedback, string GrammarFeedback, IReadOnlyList<Guid> SourceParagraphIds);

public sealed class ChapterReviewTooLargeException : Exception
{
    public ChapterReviewTooLargeException() : base("This section is too large for one review request. Split it into smaller reading sections to review it without losing source coverage.") { }
}

public sealed class ChapterReviewService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly MarginDbContext db;
    private readonly IAiClient ai;
    private readonly TimeProvider clock;
    private readonly ILogger<ChapterReviewService> logger;
    private readonly IDataProtector recoveryProtector;
    private readonly AiOptions options;

    public ChapterReviewService(MarginDbContext db, IAiClient ai, IDataProtectionProvider protection,
        IOptions<AiOptions> configured, TimeProvider clock, ILogger<ChapterReviewService> logger)
    {
        this.db = db; this.ai = ai; this.clock = clock; this.logger = logger; options = configured.Value;
        recoveryProtector = protection.CreateProtector("Margin.ChapterReview.GenerationSaveRecovery.v1");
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
        var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ChapterReviewQuestions\" SET \"AssessmentAttemptId\" = {request.SubmissionId}, \"AssessmentInputHash\" = {inputHash}, \"AssessmentLeaseExpiresAt\" = {now.AddMinutes(3)} WHERE \"Id\" = {questionId} AND (\"AssessmentAttemptId\" IS NULL OR \"AssessmentLeaseExpiresAt\" IS NULL OR \"AssessmentLeaseExpiresAt\" < {now}) AND (\"LastAssessedInputHash\" IS NULL OR \"LastAssessedInputHash\" <> {inputHash})", ct);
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
                new ChapterReviewAssessmentInput("question", question.Prompt, source, request.Text, question.AnswerGuide, questionSourceIds.ToArray()), ct), paragraphs.Select(x => x.Id).ToHashSet()), request.Text, question.Prompt, question.AnswerGuide);
            if (question.AssessmentAttemptId != request.SubmissionId) return await GetAsync(ownerId, bookId, reviewId, ct);
            var answer = new ChapterReviewAnswer { Id = request.SubmissionId, QuestionId = question.Id, Revision = question.Answers.Count == 0 ? 0 : question.Answers.Max(x => x.Revision) + 1,
                Response = request.Text, UnderstandingStatus = ToAnswerStatus(assessment.UnderstandingStatus),
                UnderstandingFeedback = assessment.UnderstandingFeedback, GrammarFeedback = assessment.GrammarFeedback,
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
        var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ChapterReviews\" SET \"SummaryAssessmentAttemptId\" = {request.SubmissionId}, \"SummaryAssessmentInputHash\" = {inputHash}, \"SummaryAssessmentLeaseExpiresAt\" = {now.AddMinutes(3)} WHERE \"Id\" = {reviewId} AND (\"SummaryAssessmentAttemptId\" IS NULL OR \"SummaryAssessmentLeaseExpiresAt\" IS NULL OR \"SummaryAssessmentLeaseExpiresAt\" < {now}) AND (\"LastSummaryAssessedInputHash\" IS NULL OR \"LastSummaryAssessedInputHash\" <> {inputHash})", ct);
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
        var complete = review.Questions.All(x => x.Answers.Count > 0) && review.SummaryAttempts.Count > 0;
        if (complete && review.Questions.All(x => x.Answers.OrderBy(a => a.Revision).Last().UnderstandingStatus == ChapterReviewAnswerStatus.Understood)
            && review.SummaryAttempts.OrderBy(x => x.Revision).Last().UnderstandingStatus == ChapterReviewAnswerStatus.Understood)
            review.Status = ChapterReviewStatus.Completed;
        else if (complete) review.Status = ChapterReviewStatus.NeedsRevisit;
        await db.SaveChangesAsync(ct);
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
        var output = JsonSerializer.Deserialize<ChapterReviewAssessmentOutput>(raw, JsonOptions) ?? throw new InvalidDataException("Review feedback returned no content.");
        if (output.UnderstandingStatus is not ("understood" or "partially_understood" or "needs_revision") || string.IsNullOrWhiteSpace(output.UnderstandingFeedback) || string.IsNullOrWhiteSpace(output.GrammarFeedback) || output.SourceParagraphIds.Any(id => !allowed.Contains(id))) throw new InvalidDataException("Review feedback returned invalid content.");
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
        return assessment with { UnderstandingStatus = "needs_revision", UnderstandingFeedback = understanding, GrammarFeedback = grammar };
    }
    private static string NormalizeWords(string value) => new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    private static HashSet<Guid> ReadIds(string json) => JsonSerializer.Deserialize<Guid[]>(json, JsonOptions)?.ToHashSet() ?? [];
    private static ChapterReviewDto Map(ChapterReview review, IReadOnlyList<Paragraph> paragraphs)
    {
        var pages = paragraphs.ToDictionary(x => x.Id, x => x.PageNumber);
        static ReviewFeedbackDto Feedback(ChapterReviewAnswerStatus status, string understanding, string grammar, string sourceIds, IReadOnlyDictionary<Guid, int> pages) => new(status switch { ChapterReviewAnswerStatus.Understood => "understood", ChapterReviewAnswerStatus.PartiallyUnderstood => "partially_understood", _ => "needs_revision" }, understanding, grammar, ReadIds(sourceIds).Where(pages.ContainsKey).Select(id => pages[id]).Distinct().Order().ToArray());
        var questions = review.Questions.OrderBy(x => x.Order).Select(q => { var a = q.Answers.OrderBy(x => x.Revision).LastOrDefault(); return new ReviewQuestionDto(q.Id, q.Order, q.Prompt, q.DraftAnswer, a?.Response, a?.Revision, a is null ? null : Feedback(a.UnderstandingStatus, a.UnderstandingFeedback, a.GrammarFeedback, a.SourceParagraphIdsJson, pages)); }).ToArray();
        var summary = review.SummaryAttempts.OrderBy(x => x.Revision).LastOrDefault();
        return new ChapterReviewDto(review.Id, review.BookId, review.ChapterSnapshotId, review.SectionTitle, review.Status.ToString().ToLowerInvariant(), review.GenerationStatus.ToString().ToLowerInvariant(), review.GenerationFailureCode, review.GenerationFailure, review.GenerationRecoveryToken, questions,
            new ReviewSummaryDto(review.SummaryPrompt, review.SummaryDraft, summary?.Response, summary?.Revision, summary is null ? null : Feedback(summary.UnderstandingStatus, summary.UnderstandingFeedback, summary.GrammarFeedback, summary.SourceParagraphIdsJson, pages)),
            review.Status == ChapterReviewStatus.NeedsRevisit || review.Status == ChapterReviewStatus.Completed, review.UpdatedAt);
    }

    private sealed record GenerationRecovery(Guid OwnerId, Guid BookId, Guid ReviewId, Guid AttemptId,
        ChapterReviewGenerationOutput Output, DateTimeOffset ExpiresAt);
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

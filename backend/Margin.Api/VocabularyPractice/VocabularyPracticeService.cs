using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Margin.Api.Ai;
using Margin.Api.Configuration;
using Margin.Api.Data;
using Margin.Api.Domain;
using Margin.Api.Vocabulary;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Margin.Api.VocabularyPractice;

public sealed class VocabularyPracticeService
{
    private readonly MarginDbContext db;
    private readonly IAiClient ai;
    private readonly AiOptions options;
    private readonly TimeProvider clock;
    private readonly ILogger<VocabularyPracticeService> logger;
    private readonly IDataProtector recoveryProtector;
    private readonly IDataProtector batchRecoveryProtector;
    private readonly IDataProtector quizRecoveryProtector;

    public VocabularyPracticeService(MarginDbContext db, IAiClient ai, IDataProtectionProvider protection,
        IOptions<AiOptions> configured, TimeProvider clock, ILogger<VocabularyPracticeService> logger)
    {
        this.db = db; this.ai = ai; options = configured.Value; this.clock = clock; this.logger = logger;
        recoveryProtector = protection.CreateProtector("Margin.VocabularyPractice.WrittenSaveRecovery.v1");
        batchRecoveryProtector = protection.CreateProtector("Margin.VocabularyPractice.WrittenBatchSaveRecovery.v1");
        quizRecoveryProtector = protection.CreateProtector("Margin.VocabularyPractice.QuizSaveRecovery.v1");
    }

    // Keeps the recognition-only unit tests small while production uses the fully injected constructor.
    public VocabularyPracticeService(MarginDbContext db, TimeProvider clock)
        : this(db, new UnconfiguredAiClient(), new EphemeralDataProtectionProvider(), Options.Create(new AiOptions()), clock,
            NullLogger<VocabularyPracticeService>.Instance) { }

    public async Task<PracticeSessionDto?> StartAsync(Guid ownerId, Guid bookId, StartPracticeRequest request, CancellationToken ct)
    {
        var duplicate = await SessionQuery(false).SingleOrDefaultAsync(x => x.Id == request.RequestId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (duplicate is not null) return Map(duplicate);
        var session = await BuildSessionAsync(ownerId, bookId, new(request.SectionId, request.StartSectionId, request.EndSectionId), request.Count, request.RequestId, request.Mode, ct);
        if (session is null) return null;
        db.VocabularyPracticeSessions.Add(session);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var existing = await SessionQuery(false).SingleOrDefaultAsync(x => x.Id == request.RequestId && x.OwnerId == ownerId && x.BookId == bookId, ct);
            if (existing is null) throw;
            return Map(existing);
        }
        return session.Mode == VocabularyPracticeSessionMode.QuickQuiz
            ? await GenerateQuizAsync(ownerId, bookId, session.Id, session.QuizGenerationAttemptId!.Value, ct)
            : Map(session);
    }

    public async Task<PracticeSessionDto?> ReplaceAsync(Guid ownerId, Guid bookId, ReplacePracticeRequest request, CancellationToken ct)
    {
        var duplicate = await SessionQuery(false).SingleOrDefaultAsync(x => x.Id == request.RequestId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (duplicate is not null) return Map(duplicate);

        var session = await BuildSessionAsync(ownerId, bookId, new(request.SectionId, request.StartSectionId, request.EndSectionId), request.Count, request.RequestId, request.Mode, ct);
        if (session is null) return null;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            var ended = await db.VocabularyPracticeSessions
                .Where(x => x.Id == request.PreviousSessionId && x.OwnerId == ownerId && x.BookId == bookId
                    && x.Status != VocabularyPracticeStatus.Completed && x.Status != VocabularyPracticeStatus.Abandoned)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Status, VocabularyPracticeStatus.Abandoned)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (ended == 0)
            {
                var concurrentDuplicate = await SessionQuery(false).SingleOrDefaultAsync(x => x.Id == request.RequestId
                    && x.OwnerId == ownerId && x.BookId == bookId, ct);
                if (concurrentDuplicate is not null)
                {
                    await transaction.RollbackAsync(ct);
                    return Map(concurrentDuplicate);
                }
                throw new InvalidOperationException("The previous practice session is no longer active. Reload Vocabulary Notes before starting another session.");
            }

            db.VocabularyPracticeSessions.Add(session);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        return session.Mode == VocabularyPracticeSessionMode.QuickQuiz
            ? await GenerateQuizAsync(ownerId, bookId, session.Id, session.QuizGenerationAttemptId!.Value, ct)
            : Map(await SessionQuery(false).SingleAsync(x => x.Id == session.Id && x.OwnerId == ownerId && x.BookId == bookId, ct));
    }

    public async Task<PracticeEligibilityDto?> GetEligibilityAsync(Guid ownerId, Guid bookId, PracticeScopeRequest request, CancellationToken ct)
    {
        var scope = await ResolveScopeAsync(ownerId, bookId, request, ct);
        if (scope is null) return null;
        var notes = await LoadScopedNotesAsync(ownerId, bookId, scope, ct);
        return new(notes.Select(CandidateKey).Distinct(StringComparer.Ordinal).Count(), scope.Title);
    }

    private async Task<VocabularyPracticeSession?> BuildSessionAsync(Guid ownerId, Guid bookId, PracticeScopeRequest requestedScope, int count,
        Guid requestId, string? requestedMode, CancellationToken ct)
    {
        var mode = ParseMode(requestedMode);
        if (mode == VocabularyPracticeSessionMode.Written && count is not (3 or 5 or 10))
            throw new ArgumentException("Choose 3, 5, or 10 words for written practice.");
        if (mode != VocabularyPracticeSessionMode.Written && count is not (10 or 15))
            throw new ArgumentException("Choose 10 or 15 words for a quick quiz.");
        var scope = await ResolveScopeAsync(ownerId, bookId, requestedScope, ct);
        if (scope is null) return null;
        var notes = await LoadScopedNotesAsync(ownerId, bookId, scope, ct);
        var practiceHistory = await db.VocabularyPracticeItems.AsNoTracking().Include(x => x.Session)
            .Include(x => x.WrittenAttempts)
            .Where(x => x.Session.OwnerId == ownerId && x.Session.BookId == bookId)
            .ToListAsync(ct);
        var history = practiceHistory.GroupBy(CandidateKey).ToDictionary(x => x.Key, SummarizePractice);
        var candidates = notes.GroupBy(CandidateKey)
            .Select(group =>
            {
                var note = group.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).First();
                var key = CandidateKey(note);
                return new PracticeCandidate(note, key, history.GetValueOrDefault(key) ?? PracticeSummary.Unpractised,
                    SelectionTieBreak(requestId, key));
            }).ToArray();
        var selected = RotateCandidates(candidates, count);

        var priorSessions = await db.VocabularyPracticeSessions.AsNoTracking().Include(x => x.Items)
            .Where(x => x.OwnerId == ownerId && x.BookId == bookId && x.ScopeStartParagraphId == scope.StartParagraphId
                && x.ScopeEndParagraphId == scope.EndParagraphId)
            .ToListAsync(ct);
        var previous = priorSessions.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        if (previous is not null && candidates.Length > selected.Count)
        {
            var previousKeys = previous.Items.Select(CandidateKey).ToHashSet(StringComparer.Ordinal);
            var selectedKeys = selected.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
            if (previousKeys.SetEquals(selectedKeys))
            {
                var replacement = RankCandidates(candidates).First(x => !selectedKeys.Contains(x.Key));
                selected[^1] = replacement;
            }
        }
        if (selected.Count == 0) throw new InvalidOperationException("No saved vocabulary is available in this scope. Look up a word while reading, then return to practise it.");

        var now = clock.GetUtcNow();
        var session = new VocabularyPracticeSession { Id = requestId, OwnerId = ownerId, BookId = bookId,
            ScopeStartParagraphId = scope.StartParagraphId, ScopeEndParagraphId = scope.EndParagraphId, ScopeTitle = scope.Title,
            Mode = mode, RequestedCount = count, CreatedAt = now, UpdatedAt = now };
        for (var i = 0; i < selected.Count; i++) session.Items.Add(CreateItem(selected[i].Note, i, mode));
        if (mode == VocabularyPracticeSessionMode.Written)
        {
            session.Status = VocabularyPracticeStatus.Written;
            session.WrittenStartedAt = now;
            for (var i = 0; i < session.Items.Count; i++) session.Items[i].WrittenOrder = i;
        }
        else if (mode == VocabularyPracticeSessionMode.QuickQuiz)
        {
            session.Status = VocabularyPracticeStatus.Recognition;
            session.QuizGenerationStatus = QuizGenerationStatus.Pending;
            session.QuizGenerationAttemptId = Guid.NewGuid();
        }
        return session;
    }

    private async Task<ResolvedPracticeScope?> ResolveScopeAsync(Guid ownerId, Guid bookId, PracticeScopeRequest request, CancellationToken ct)
    {
        var ownsBook = await db.Books.AsNoTracking().AnyAsync(x => x.Id == bookId && x.OwnerId == ownerId, ct);
        if (!ownsBook) return null;
        var hasSingle = request.SectionId is not null;
        var hasRange = request.StartSectionId is not null || request.EndSectionId is not null;
        if (hasSingle && hasRange) throw new ArgumentException("Choose either one section or a section range.");
        if (!hasSingle && !hasRange) return new(null, null, null, null, "All saved vocabulary in this book");
        if (hasRange && (request.StartSectionId is null || request.EndSectionId is null))
            throw new ArgumentException("Choose both a starting and ending section.");

        var sections = await db.Chapters.AsNoTracking().Where(x => x.BookId == bookId)
            .OrderBy(x => x.Order).ThenBy(x => x.StartReadingOrder).ToListAsync(ct);
        var startId = request.SectionId ?? request.StartSectionId!.Value;
        var endId = request.SectionId ?? request.EndSectionId!.Value;
        var start = sections.FirstOrDefault(x => x.Id == startId);
        var end = sections.FirstOrDefault(x => x.Id == endId);
        if (start is null || end is null) throw new ArgumentException("That saved reading section is no longer available. Choose the scope again.");
        if (start.Order > end.Order || start.StartReadingOrder > end.EndReadingOrder)
            throw new ArgumentException("The From section must come before or match the Through section.");
        var endParagraphId = await db.Paragraphs.AsNoTracking()
            .Where(x => x.BookId == bookId && x.ReadingOrder == end.EndReadingOrder)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct)
            ?? throw new ArgumentException("The selected range no longer matches this book. Choose the scope again.");
        var title = start.Id == end.Id ? start.Title : $"{start.Title} through {end.Title}";
        return new(start.StartReadingOrder, end.EndReadingOrder, start.StartParagraphId, endParagraphId, title);
    }

    private Task<List<VocabularyNote>> LoadScopedNotesAsync(Guid ownerId, Guid bookId, ResolvedPracticeScope scope, CancellationToken ct) =>
        (from note in db.VocabularyNotes.AsNoTracking()
         join paragraph in db.Paragraphs.AsNoTracking() on note.ParagraphId equals paragraph.Id
         where note.OwnerId == ownerId && note.BookId == bookId && note.Status == VocabularyGenerationStatus.Ready
             && (scope.StartReadingOrder == null || paragraph.ReadingOrder >= scope.StartReadingOrder && paragraph.ReadingOrder <= scope.EndReadingOrder)
         select note).ToListAsync(ct);

    public async Task<PracticeSessionDto?> GetAsync(Guid ownerId, Guid bookId, Guid sessionId, CancellationToken ct)
    {
        var session = await SessionQuery(false).SingleOrDefaultAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        return session is null ? null : Map(session);
    }

    public async Task<PracticeSessionDto?> RetryQuizAsync(Guid ownerId, Guid bookId, Guid sessionId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var session = await SessionQuery().SingleOrDefaultAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (session is null) return null;
        EnsureNotAbandoned(session);
        if (session.Mode != VocabularyPracticeSessionMode.QuickQuiz) throw new ArgumentException("This is not a quick-quiz session.");
        if (session.QuizGenerationStatus == QuizGenerationStatus.Ready) return Map(session);
        if (session.QuizGenerationStatus == QuizGenerationStatus.Pending
            && session.UpdatedAt > clock.GetUtcNow().AddMinutes(-Math.Clamp(options.ReservationMinutes, 1, 15)))
            throw new InvalidOperationException("Quiz questions are already being prepared. Check the saved session instead of starting another request.");
        session.QuizGenerationStatus = QuizGenerationStatus.Pending;
        session.QuizGenerationAttemptId = Guid.NewGuid();
        session.QuizGenerationFailureCode = session.QuizGenerationFailureMessage = null;
        session.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return await GenerateQuizAsync(ownerId, bookId, sessionId, session.QuizGenerationAttemptId.Value, ct);
    }

    public async Task<PracticeSessionDto?> RetryQuizSaveAsync(Guid ownerId, Guid bookId, string token, CancellationToken ct)
    {
        QuizRecovery payload;
        try { payload = JsonSerializer.Deserialize<QuizRecovery>(quizRecoveryProtector.Unprotect(token))!; }
        catch (Exception exception) when (exception is not OperationCanceledException) { throw new ArgumentException("The quiz save-recovery link is invalid or has expired."); }
        if (payload is null || payload.OwnerId != ownerId || payload.BookId != bookId || payload.ExpiresAt < clock.GetUtcNow())
            throw new ArgumentException("The quiz save-recovery link is invalid or has expired.");
        var exists = await db.VocabularyPracticeSessions.AsNoTracking().AnyAsync(x => x.Id == payload.SessionId && x.OwnerId == ownerId
            && x.BookId == bookId && x.QuizGenerationAttemptId == payload.AttemptId, ct);
        if (!exists) return null;
        return await PersistQuizAsync(ownerId, bookId, payload.SessionId, payload.AttemptId, payload.Output, ct);
    }

    private async Task<PracticeSessionDto> GenerateQuizAsync(Guid ownerId, Guid bookId, Guid sessionId, Guid attemptId, CancellationToken requestCancellation)
    {
        try
        {
            if (!ai.IsConfigured) throw new AiProviderException("ai_not_configured", "Quick quiz generation is unavailable until the AI provider is configured.");
            var session = await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, requestCancellation);
            var selected = session.Items.OrderBy(x => x.Order).Select(x => new QuizTargetAiInput(x.Id, x.SelectedText, x.ContextualMeaning, x.SourceSentence)).ToArray();
            var candidateRows = await db.VocabularyNotes.AsNoTracking().Where(x => x.OwnerId == ownerId && x.BookId == bookId
                    && x.Status == VocabularyGenerationStatus.Ready)
                .Select(x => new { x.SelectedText, x.CreatedAt }).ToListAsync(requestCancellation);
            var savedCandidates = candidateRows.OrderBy(x => x.CreatedAt).Select(x => x.SelectedText)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 5, 90)));
            var raw = await ai.CompleteStructuredAsync("vocabulary_quiz_generation", new QuizGenerationAiInput(selected, savedCandidates), timeout.Token);
            var output = QuizQuestionValidator.Parse(raw, selected.ToDictionary(x => x.TargetId, x => x.SelectedText));
            return await PersistQuizAsync(ownerId, bookId, sessionId, attemptId, output, requestCancellation);
        }
        catch (AiProviderException exception)
        {
            await MarkQuizFailedAsync(ownerId, bookId, sessionId, attemptId, exception.Code, exception.Message, requestCancellation);
        }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested)
        {
            await MarkQuizFailedAsync(ownerId, bookId, sessionId, attemptId, "ai_timeout", "Quiz generation took too long. The provider may still have received it.", CancellationToken.None);
        }
        catch (InvalidDataException exception)
        {
            await MarkQuizFailedAsync(ownerId, bookId, sessionId, attemptId, "ai_malformed_output", exception.Message, requestCancellation);
        }
        db.ChangeTracker.Clear();
        return Map(await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, requestCancellation));
    }

    private async Task<PracticeSessionDto> PersistQuizAsync(Guid ownerId, Guid bookId, Guid sessionId, Guid attemptId,
        QuizGenerationAiOutput output, CancellationToken ct)
    {
        Exception? last = null;
        for (var save = 0; save < 3; save++)
        {
            try
            {
                db.ChangeTracker.Clear();
                var session = await SessionQuery().SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
                if (session.QuizGenerationAttemptId != attemptId) throw new InvalidOperationException("A newer quiz-generation attempt replaced this result.");
                if (session.QuizGenerationStatus == QuizGenerationStatus.Ready) return Map(session);
                var byId = output.Questions.ToDictionary(x => x.TargetId);
                foreach (var item in session.Items)
                {
                    var question = byId[item.Id];
                    item.QuestionSentence = question.Sentence;
                    item.ChoicesJson = JsonSerializer.Serialize(question.Choices);
                    item.Mode = VocabularyQuestionMode.Choice;
                }
                session.QuizGenerationStatus = QuizGenerationStatus.Ready;
                session.QuizGenerationFailureCode = session.QuizGenerationFailureMessage = null;
                session.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                return Map(session);
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                last = exception;
                if (save < 2) await Task.Delay(75 * (save + 1), ct);
            }
        }
        logger.LogWarning(last, "Validated quiz questions could not be saved. session={SessionId} attempt={AttemptId}", sessionId, attemptId);
        db.ChangeTracker.Clear();
        var failed = await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        var expires = clock.GetUtcNow().AddMinutes(Math.Clamp(options.SaveRecoveryMinutes, 5, 60));
        var token = quizRecoveryProtector.Protect(JsonSerializer.Serialize(new QuizRecovery(ownerId, bookId, sessionId, attemptId, output, expires)));
        return Map(failed, quizStatus: "couldntSave", quizRecoveryToken: token,
            quizRecoveryCode: "database_save_failed", quizRecoveryMessage: "Questions were generated, but couldn’t be saved.");
    }

    private async Task MarkQuizFailedAsync(Guid ownerId, Guid bookId, Guid sessionId, Guid attemptId, string code, string message, CancellationToken ct)
    {
        await db.VocabularyPracticeSessions.Where(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId
                && x.QuizGenerationAttemptId == attemptId && x.QuizGenerationStatus == QuizGenerationStatus.Pending)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.QuizGenerationStatus, QuizGenerationStatus.Failed)
                .SetProperty(x => x.QuizGenerationFailureCode, code)
                .SetProperty(x => x.QuizGenerationFailureMessage, message.Length <= 500 ? message : message[..500])
                .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
    }

    public async Task<PracticeSessionDto?> SubmitAsync(Guid ownerId, Guid bookId, Guid sessionId, Guid itemId, SubmitRecognitionRequest request, CancellationToken ct)
    {
        var session = await SessionQuery().SingleOrDefaultAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (session is null) return null;
        EnsureNotAbandoned(session);
        if (session.Mode == VocabularyPracticeSessionMode.Written)
            throw new InvalidOperationException("This session uses written practice, not recognition questions.");
        if (session.Mode == VocabularyPracticeSessionMode.QuickQuiz && session.QuizGenerationStatus != QuizGenerationStatus.Ready)
            throw new InvalidOperationException("The quiz questions are not ready yet.");
        var item = session.Items.SingleOrDefault(x => x.Id == itemId) ?? throw new ArgumentException("That question is not in this session.");
        if (item.RecognitionAnsweredAt is not null) return Map(session);
        var answer = request.Answer?.Trim();
        if (!request.NotSure && string.IsNullOrWhiteSpace(answer)) throw new ArgumentException("Choose an answer, type an answer, or select Not sure.");
        if (answer?.Length > 320) throw new ArgumentException("That answer is too long.");
        if (!request.NotSure && item.Mode == VocabularyQuestionMode.Choice
            && !(JsonSerializer.Deserialize<string[]>(item.ChoicesJson) ?? []).Contains(answer, StringComparer.Ordinal))
            throw new ArgumentException("Choose one of the answers shown for this question.");
        item.SubmittedAnswer = request.NotSure ? null : answer;
        item.RecognitionSkipped = request.NotSure;
        item.RecognitionCorrect = !request.NotSure && AnswerMatches(answer!, item.SelectedText);
        item.RecognitionAnsweredAt = clock.GetUtcNow();
        session.UpdatedAt = item.RecognitionAnsweredAt.Value;
        if (session.Items.All(x => x.RecognitionAnsweredAt is not null))
            session.Status = session.Mode == VocabularyPracticeSessionMode.QuickQuiz ? VocabularyPracticeStatus.Completed : VocabularyPracticeStatus.Written;
        await db.SaveChangesAsync(ct);
        return Map(session);
    }

    public async Task<PracticeSessionDto?> StartWrittenAsync(Guid ownerId, Guid bookId, Guid sessionId, StartWrittenRequest request, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var session = await SessionQuery().SingleOrDefaultAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (session is null) return null;
        EnsureNotAbandoned(session);
        if (session.Mode != VocabularyPracticeSessionMode.Legacy)
            throw new InvalidOperationException("This session does not use the legacy recognition-then-written flow.");
        if (session.Items.Any(x => x.RecognitionAnsweredAt is null)) throw new InvalidOperationException("Finish recognition before starting written practice.");
        if (session.WrittenStartedAt is not null) return Map(session);
        var selected = session.Items.OrderBy(x => x.RecognitionCorrect == true && !x.RecognitionSkipped ? 1 : 0)
            .ThenBy(x => x.Order).Take(3).ToArray();
        for (var i = 0; i < selected.Length; i++) selected[i].WrittenOrder = i;
        session.Status = VocabularyPracticeStatus.Written;
        session.WrittenStartedAt = session.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Map(session);
    }

    public async Task<PracticeSessionDto?> SubmitWrittenAsync(Guid ownerId, Guid bookId, Guid sessionId, Guid itemId, SubmitWrittenRequest request, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var meaning = request.Meaning.Trim(); var sentence = request.Sentence.Trim();
        if (meaning.Length is 0 or > 2000 || sentence.Length is 0 or > 2000)
            throw new ArgumentException("Complete both fields using no more than 2,000 characters each.");
        var session = await SessionQuery().SingleOrDefaultAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (session is null) return null;
        EnsureNotAbandoned(session);
        var item = session.Items.SingleOrDefault(x => x.Id == itemId && x.WrittenOrder != null)
            ?? throw new ArgumentException("That word is not part of this written practice.");
        var duplicate = item.WrittenAttempts.SingleOrDefault(x => x.Id == request.SubmissionId);
        if (duplicate is not null) return Map(session);
        if (item.WrittenAttempts.Any(x => x.Status == WrittenAssessmentStatus.Pending && x.Id == item.ActiveWrittenAttemptId))
            throw new InvalidOperationException("This answer is already being assessed. Check its status before trying again.");

        var now = clock.GetUtcNow();
        var attempt = new VocabularyWrittenAttempt
        {
            Id = request.SubmissionId, PracticeItemId = item.Id,
            Revision = item.WrittenAttempts.Count == 0 ? 0 : item.WrittenAttempts.Max(x => x.Revision) + 1,
            MeaningAnswer = meaning, SentenceAnswer = sentence, Status = WrittenAssessmentStatus.Pending,
            ProviderLabel = ai.ProviderLabel, Model = ai.Model, CreatedAt = now, UpdatedAt = now
        };
        item.WrittenSkipped = false; item.WrittenSkippedAt = null; item.ActiveWrittenAttemptId = attempt.Id;
        item.WrittenAttempts.Add(attempt); db.VocabularyWrittenAttempts.Add(attempt); session.UpdatedAt = now;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var current = await SessionQuery(false).SingleOrDefaultAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
            if (current?.Items.SelectMany(x => x.WrittenAttempts).Any(x => x.Id == request.SubmissionId) == true) return Map(current);
            throw;
        }
        return await GenerateWrittenAsync(ownerId, bookId, sessionId, item, attempt, ct);
    }

    public async Task<PracticeSessionDto?> SubmitWrittenBatchAsync(Guid ownerId, Guid bookId, Guid sessionId,
        SubmitWrittenBatchRequest request, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        if (request.Responses is null || request.Responses.Count is < 1 or > 10)
            throw new ArgumentException("Submit between one and ten completed responses for review.");
        if (request.Responses.Select(x => x.ItemId).Distinct().Count() != request.Responses.Count
            || request.Responses.Select(x => x.SubmissionId).Distinct().Count() != request.Responses.Count)
            throw new ArgumentException("Each submitted response must have a unique item and submission ID.");
        foreach (var response in request.Responses)
            if (string.IsNullOrWhiteSpace(response.Meaning) || string.IsNullOrWhiteSpace(response.Sentence)
                || response.Meaning.Trim().Length > 2000 || response.Sentence.Trim().Length > 2000)
                throw new ArgumentException("Complete each submitted meaning and sentence using no more than 2,000 characters per field.");

        var session = await SessionQuery(false).SingleOrDefaultAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (session is null) return null;
        EnsureNotAbandoned(session);
        if (session.Mode != VocabularyPracticeSessionMode.Written && session.WrittenStartedAt is null)
            throw new InvalidOperationException("This session is not in written practice.");
        var byItem = session.Items.Where(x => x.WrittenOrder != null).ToDictionary(x => x.Id);
        if (request.Responses.Any(x => !byItem.ContainsKey(x.ItemId)))
            throw new ArgumentException("A submitted response is not part of this written practice.");
        var submissionIds = request.Responses.Select(x => x.SubmissionId).ToHashSet();
        var existing = session.Items.SelectMany(x => x.WrittenAttempts).Where(x => submissionIds.Contains(x.Id)).ToArray();
        if (existing.Length == request.Responses.Count) return Map(session);
        if (existing.Length != 0) throw new InvalidOperationException("This batch only partially matches an existing submission.");
        if (request.Responses.Any(x => byItem[x.ItemId].WrittenAttempts.Any(a => a.Status == WrittenAssessmentStatus.Ready)))
            throw new InvalidOperationException("Use Submit revision to reassess a response that already has feedback.");

        var now = clock.GetUtcNow();
        var inputHash = BatchInputHash(request.Responses);
        Task<int> ReserveAsync(IQueryable<VocabularyPracticeSession> candidates) => candidates.ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.WrittenBatchStatus, WrittenBatchStatus.Pending)
                .SetProperty(x => x.WrittenBatchAttemptId, request.BatchId)
                .SetProperty(x => x.WrittenBatchInputHash, inputHash)
                .SetProperty(x => x.WrittenBatchLeaseExpiresAt, now.AddMinutes(Math.Clamp(options.ReservationMinutes, 1, 15)))
                .SetProperty(x => x.WrittenBatchFailureCode, (string?)null)
                .SetProperty(x => x.WrittenBatchFailureMessage, (string?)null)
                .SetProperty(x => x.UpdatedAt, now), ct);
        var candidates = db.VocabularyPracticeSessions.Where(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId);
        var reserved = await ReserveAsync(candidates.Where(x => x.WrittenBatchStatus != WrittenBatchStatus.Pending));
        if (reserved == 0) reserved = await ReserveAsync(candidates.Where(x => x.WrittenBatchStatus == WrittenBatchStatus.Pending
            && x.WrittenBatchLeaseExpiresAt == null));
        if (reserved == 0) reserved = await ReserveAsync(candidates.Where(x => x.WrittenBatchStatus == WrittenBatchStatus.Pending
            && x.WrittenBatchLeaseExpiresAt < now));
        if (reserved == 0)
            return Map(await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct));

        db.ChangeTracker.Clear();
        session = await SessionQuery().SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        foreach (var response in request.Responses)
        {
            var item = session.Items.Single(x => x.Id == response.ItemId);
            var attempt = new VocabularyWrittenAttempt
            {
                Id = response.SubmissionId, PracticeItemId = item.Id,
                Revision = item.WrittenAttempts.Count == 0 ? 0 : item.WrittenAttempts.Max(x => x.Revision) + 1,
                MeaningAnswer = response.Meaning.Trim(), SentenceAnswer = response.Sentence.Trim(),
                Status = WrittenAssessmentStatus.Pending, ProviderLabel = ai.ProviderLabel, Model = ai.Model,
                CreatedAt = now, UpdatedAt = now
            };
            item.ActiveWrittenAttemptId = attempt.Id; item.WrittenSkipped = false; item.WrittenSkippedAt = null;
            item.WrittenAttempts.Add(attempt); db.VocabularyWrittenAttempts.Add(attempt);
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var raced = await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
            if (raced.Items.SelectMany(x => x.WrittenAttempts).Count(x => submissionIds.Contains(x.Id)) == request.Responses.Count) return Map(raced);
            await ClearBatchReservationAsync(sessionId, request.BatchId, CancellationToken.None);
            throw;
        }
        return await GenerateWrittenBatchAsync(ownerId, bookId, sessionId, request.BatchId, inputHash, ct);
    }

    public async Task<PracticeSessionDto?> RetryWrittenBatchSaveAsync(Guid ownerId, Guid bookId, string token, CancellationToken ct)
    {
        WrittenBatchRecovery payload;
        try { payload = JsonSerializer.Deserialize<WrittenBatchRecovery>(batchRecoveryProtector.Unprotect(token))!; }
        catch (Exception exception) when (exception is not OperationCanceledException) { throw new ArgumentException("The batch save-recovery link is invalid or has expired."); }
        if (payload is null || payload.OwnerId != ownerId || payload.BookId != bookId || payload.ExpiresAt < clock.GetUtcNow())
            throw new ArgumentException("The batch save-recovery link is invalid or has expired.");
        return await PersistWrittenBatchAsync(ownerId, bookId, payload.SessionId, payload.BatchId, payload.InputHash,
            payload.AttemptIds, payload.Outputs, ct);
    }

    public async Task<PracticeSessionDto?> SkipWrittenAsync(Guid ownerId, Guid bookId, Guid sessionId, Guid itemId, SkipWrittenRequest request, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var session = await SessionQuery().SingleOrDefaultAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (session is null) return null;
        EnsureNotAbandoned(session);
        var item = session.Items.SingleOrDefault(x => x.Id == itemId && x.WrittenOrder != null)
            ?? throw new ArgumentException("That word is not part of this written practice.");
        if (!item.WrittenAttempts.Any(x => x.Status == WrittenAssessmentStatus.Ready))
        {
            item.WrittenSkipped = true; item.WrittenSkippedAt = clock.GetUtcNow(); item.ActiveWrittenAttemptId = null;
            session.UpdatedAt = item.WrittenSkippedAt.Value;
        }
        CompleteIfFinished(session);
        await db.SaveChangesAsync(ct);
        return Map(session);
    }

    public async Task<PracticeSessionDto?> RetryWrittenSaveAsync(Guid ownerId, Guid bookId, string token, CancellationToken ct)
    {
        WrittenRecovery payload;
        try { payload = JsonSerializer.Deserialize<WrittenRecovery>(recoveryProtector.Unprotect(token))!; }
        catch (Exception exception) when (exception is not OperationCanceledException) { throw new ArgumentException("The save-recovery link is invalid or has expired."); }
        if (payload is null || payload.OwnerId != ownerId || payload.BookId != bookId || payload.ExpiresAt < clock.GetUtcNow())
            throw new ArgumentException("The save-recovery link is invalid or has expired.");
        var session = await SessionQuery().SingleOrDefaultAsync(x => x.Id == payload.SessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        if (session is null) return null;
        EnsureNotAbandoned(session);
        var item = session.Items.SingleOrDefault(x => x.Id == payload.ItemId);
        var attempt = item?.WrittenAttempts.SingleOrDefault(x => x.Id == payload.AttemptId);
        if (item is null || attempt is null || item.ActiveWrittenAttemptId != attempt.Id)
            throw new InvalidOperationException("A newer assessment replaced this result.");
        if (attempt.Status == WrittenAssessmentStatus.Ready) return Map(session);
        return await PersistWrittenAsync(ownerId, bookId, session.Id, item.Id, attempt.Id, payload.Output, ct);
    }

    private async Task<PracticeSessionDto> GenerateWrittenAsync(Guid ownerId, Guid bookId, Guid sessionId,
        VocabularyPracticeItem item, VocabularyWrittenAttempt attempt, CancellationToken requestCancellation)
    {
        try
        {
            if (!ai.IsConfigured) throw new AiProviderException("ai_not_configured", "Written feedback is unavailable until the AI provider is configured.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 5, 90)));
            var raw = await ai.CompleteStructuredAsync("vocabulary_written_assessment",
                new WrittenAssessmentAiInput(item.SelectedText, item.SourceSentence, item.ContextualMeaning,
                    attempt.MeaningAnswer, attempt.SentenceAnswer), timeout.Token);
            var output = WrittenAssessmentValidator.Parse(raw);
            return await PersistWrittenAsync(ownerId, bookId, sessionId, item.Id, attempt.Id, output, requestCancellation);
        }
        catch (AiProviderException exception)
        {
            await MarkWrittenFailedAsync(item.Id, attempt.Id, exception.Code, exception.Message, requestCancellation);
        }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested)
        {
            await MarkWrittenFailedAsync(item.Id, attempt.Id, "ai_timeout", "The assessment took too long. The provider may still have received it.", CancellationToken.None);
        }
        catch (InvalidDataException exception)
        {
            await MarkWrittenFailedAsync(item.Id, attempt.Id, "ai_malformed_output", exception.Message, requestCancellation);
        }
        db.ChangeTracker.Clear();
        return Map(await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, requestCancellation));
    }

    private async Task<PracticeSessionDto> GenerateWrittenBatchAsync(Guid ownerId, Guid bookId, Guid sessionId,
        Guid batchId, string inputHash, CancellationToken requestCancellation)
    {
        var session = await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, requestCancellation);
        var pending = session.Items.Where(x => x.ActiveWrittenAttemptId != null)
            .Select(item => new { Item = item, Attempt = item.WrittenAttempts.SingleOrDefault(a => a.Id == item.ActiveWrittenAttemptId) })
            .Where(x => x.Attempt?.Status == WrittenAssessmentStatus.Pending).ToArray();
        var attemptIds = pending.ToDictionary(x => x.Item.Id, x => x.Attempt!.Id);
        try
        {
            if (session.WrittenBatchAttemptId != batchId || session.WrittenBatchInputHash != inputHash || pending.Length is < 1 or > 10)
                throw new InvalidOperationException("A newer written-review batch replaced this request.");
            if (!ai.IsConfigured) throw new AiProviderException("ai_not_configured", "Written feedback is unavailable until the AI provider is configured.");
            var input = new WrittenBatchAssessmentAiInput(pending.OrderBy(x => x.Item.WrittenOrder).Select(x =>
                new WrittenBatchAssessmentItem(x.Item.Id, x.Item.SelectedText, x.Item.SourceSentence, x.Item.ContextualMeaning,
                    x.Attempt!.MeaningAnswer, x.Attempt.SentenceAnswer)).ToArray());
            var raw = await ai.CompleteStructuredAsync("vocabulary_written_assessment_batch", input, requestCancellation);
            var outputs = WrittenAssessmentValidator.ParseBatch(raw, attemptIds.Keys);
            return await PersistWrittenBatchAsync(ownerId, bookId, sessionId, batchId, inputHash, attemptIds, outputs, requestCancellation);
        }
        catch (AiProviderException exception)
        {
            await MarkWrittenBatchFailedAsync(ownerId, bookId, sessionId, batchId, attemptIds.Values, exception.Code, exception.Message, requestCancellation);
        }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested)
        {
            await MarkWrittenBatchFailedAsync(ownerId, bookId, sessionId, batchId, attemptIds.Values, "ai_timeout",
                "Reviewing the responses took too long. The provider may still have received them.", CancellationToken.None);
        }
        catch (InvalidDataException exception)
        {
            await MarkWrittenBatchFailedAsync(ownerId, bookId, sessionId, batchId, attemptIds.Values, "ai_malformed_output", exception.Message, requestCancellation);
        }
        db.ChangeTracker.Clear();
        return Map(await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, requestCancellation));
    }

    private async Task<PracticeSessionDto> PersistWrittenBatchAsync(Guid ownerId, Guid bookId, Guid sessionId,
        Guid batchId, string inputHash, IReadOnlyDictionary<Guid, Guid> attemptIds,
        IReadOnlyDictionary<Guid, WrittenAssessmentAiOutput> outputs, CancellationToken ct)
    {
        if (outputs.Count != attemptIds.Count || attemptIds.Keys.Any(id => !outputs.ContainsKey(id)))
            throw new InvalidOperationException("The validated batch no longer matches its saved attempts.");
        Exception? last = null;
        for (var save = 0; save < 3; save++)
        {
            try
            {
                db.ChangeTracker.Clear();
                var session = await SessionQuery().SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
                if (session.WrittenBatchAttemptId != batchId || session.WrittenBatchInputHash != inputHash)
                    throw new InvalidOperationException("A newer written-review batch replaced this result.");
                var now = clock.GetUtcNow();
                foreach (var pair in attemptIds)
                {
                    var item = session.Items.SingleOrDefault(x => x.Id == pair.Key)
                        ?? throw new InvalidOperationException("A reviewed word is no longer part of this session.");
                    var attempt = item.WrittenAttempts.SingleOrDefault(x => x.Id == pair.Value)
                        ?? throw new InvalidOperationException("A reviewed response is no longer available.");
                    if (item.ActiveWrittenAttemptId != attempt.Id)
                        throw new InvalidOperationException("A newer revision replaced this batch result.");
                    if (attempt.Status == WrittenAssessmentStatus.Ready) continue;
                    if (attempt.Status != WrittenAssessmentStatus.Pending)
                        throw new InvalidOperationException("This batch is no longer waiting to be saved.");
                    var output = outputs[item.Id];
                    attempt.Status = WrittenAssessmentStatus.Ready;
                    attempt.MeaningUnderstood = output.MeaningUnderstood; attempt.MeaningFeedback = output.MeaningFeedback;
                    attempt.UsageCorrect = output.UsageCorrect; attempt.UsageFeedback = output.UsageFeedback;
                    attempt.GrammarCorrect = output.GrammarCorrect; attempt.GrammarFeedback = output.GrammarFeedback;
                    attempt.SuggestedCorrection = output.SuggestedCorrection; attempt.FailureCode = attempt.FailureMessage = null;
                    attempt.UpdatedAt = now;
                }
                session.WrittenBatchStatus = WrittenBatchStatus.Ready;
                session.WrittenBatchLeaseExpiresAt = null;
                session.WrittenBatchFailureCode = session.WrittenBatchFailureMessage = null;
                session.UpdatedAt = now;
                CompleteIfFinished(session);
                await db.SaveChangesAsync(ct);
                return Map(session);
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                last = exception;
                if (save < 2) await Task.Delay(75 * (save + 1), ct);
            }
        }
        logger.LogWarning(last, "Validated written batch could not be saved. session={SessionId} batch={BatchId}", sessionId, batchId);
        db.ChangeTracker.Clear();
        var failed = await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        var expires = clock.GetUtcNow().AddMinutes(Math.Clamp(options.SaveRecoveryMinutes, 5, 60));
        var token = batchRecoveryProtector.Protect(JsonSerializer.Serialize(
            new WrittenBatchRecovery(ownerId, bookId, sessionId, batchId, inputHash, attemptIds, outputs, expires)));
        return Map(failed, writtenBatchStatus: "couldntSave", writtenBatchRecoveryToken: token,
            writtenBatchErrorCode: "database_save_failed", writtenBatchError: "Feedback was generated, but couldn’t be saved.");
    }

    private async Task MarkWrittenBatchFailedAsync(Guid ownerId, Guid bookId, Guid sessionId, Guid batchId,
        IEnumerable<Guid> attemptIds, string code, string message, CancellationToken ct)
    {
        var ids = attemptIds.ToArray();
        try
        {
            await db.VocabularyWrittenAttempts.Where(x => ids.Contains(x.Id) && x.Status == WrittenAssessmentStatus.Pending
                    && x.PracticeItem.SessionId == sessionId && x.PracticeItem.Session.OwnerId == ownerId && x.PracticeItem.Session.BookId == bookId
                    && x.PracticeItem.ActiveWrittenAttemptId == x.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Status, WrittenAssessmentStatus.Failed)
                    .SetProperty(x => x.FailureCode, code).SetProperty(x => x.FailureMessage, message.Length <= 500 ? message : message[..500])
                    .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
            await db.VocabularyPracticeSessions.Where(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId
                    && x.WrittenBatchAttemptId == batchId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.WrittenBatchStatus, WrittenBatchStatus.Failed)
                    .SetProperty(x => x.WrittenBatchLeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(x => x.WrittenBatchFailureCode, code)
                    .SetProperty(x => x.WrittenBatchFailureMessage, message.Length <= 500 ? message : message[..500])
                    .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { logger.LogWarning(exception, "Could not persist written batch failure. session={SessionId} batch={BatchId}", sessionId, batchId); }
    }

    private Task ClearBatchReservationAsync(Guid sessionId, Guid batchId, CancellationToken ct) =>
        db.VocabularyPracticeSessions.Where(x => x.Id == sessionId && x.WrittenBatchAttemptId == batchId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.WrittenBatchStatus, WrittenBatchStatus.Failed)
                .SetProperty(x => x.WrittenBatchLeaseExpiresAt, (DateTimeOffset?)null), ct);

    private async Task<PracticeSessionDto> PersistWrittenAsync(Guid ownerId, Guid bookId, Guid sessionId, Guid itemId,
        Guid attemptId, WrittenAssessmentAiOutput output, CancellationToken ct)
    {
        Exception? last = null;
        for (var save = 0; save < 3; save++)
        {
            try
            {
                var now = clock.GetUtcNow();
                var changed = await db.VocabularyWrittenAttempts.Where(x => x.Id == attemptId && x.PracticeItemId == itemId
                        && x.PracticeItem.ActiveWrittenAttemptId == attemptId && x.Status == WrittenAssessmentStatus.Pending
                        && x.PracticeItem.Session.OwnerId == ownerId && x.PracticeItem.Session.BookId == bookId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.Status, WrittenAssessmentStatus.Ready)
                        .SetProperty(x => x.MeaningUnderstood, output.MeaningUnderstood)
                        .SetProperty(x => x.MeaningFeedback, output.MeaningFeedback)
                        .SetProperty(x => x.UsageCorrect, output.UsageCorrect)
                        .SetProperty(x => x.UsageFeedback, output.UsageFeedback)
                        .SetProperty(x => x.GrammarCorrect, output.GrammarCorrect)
                        .SetProperty(x => x.GrammarFeedback, output.GrammarFeedback)
                        .SetProperty(x => x.SuggestedCorrection, output.SuggestedCorrection)
                        .SetProperty(x => x.FailureCode, (string?)null).SetProperty(x => x.FailureMessage, (string?)null)
                        .SetProperty(x => x.UpdatedAt, now), ct);
                db.ChangeTracker.Clear();
                var session = await SessionQuery().SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
                var current = session.Items.SelectMany(x => x.WrittenAttempts).SingleOrDefault(x => x.Id == attemptId);
                if (changed == 0 && current?.Status != WrittenAssessmentStatus.Ready)
                    throw new InvalidOperationException("A newer assessment replaced this result.");
                CompleteIfFinished(session); session.UpdatedAt = now; await db.SaveChangesAsync(ct);
                return Map(session);
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                last = exception;
                if (save < 2) await Task.Delay(75 * (save + 1), ct);
            }
        }
        logger.LogWarning(last, "A validated written assessment could not be saved. attempt={AttemptId}", attemptId);
        db.ChangeTracker.Clear();
        var failedSession = await SessionQuery(false).SingleAsync(x => x.Id == sessionId && x.OwnerId == ownerId && x.BookId == bookId, ct);
        var failedAttempt = failedSession.Items.SelectMany(x => x.WrittenAttempts).Single(x => x.Id == attemptId);
        var expires = clock.GetUtcNow().AddMinutes(Math.Clamp(options.SaveRecoveryMinutes, 5, 60));
        var token = recoveryProtector.Protect(JsonSerializer.Serialize(new WrittenRecovery(ownerId, bookId, sessionId, itemId, attemptId, output, expires)));
        return Map(failedSession, attemptId, token, "database_save_failed", "Feedback was generated, but couldn’t be saved.", output);
    }

    private async Task MarkWrittenFailedAsync(Guid itemId, Guid attemptId, string code, string message, CancellationToken ct)
    {
        try
        {
            await db.VocabularyWrittenAttempts.Where(x => x.Id == attemptId && x.PracticeItemId == itemId
                    && x.PracticeItem.ActiveWrittenAttemptId == attemptId && x.Status == WrittenAssessmentStatus.Pending)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Status, WrittenAssessmentStatus.Failed)
                    .SetProperty(x => x.FailureCode, code).SetProperty(x => x.FailureMessage, message.Length <= 500 ? message : message[..500])
                    .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        { logger.LogWarning(exception, "Could not persist written assessment failure. attempt={AttemptId}", attemptId); }
    }

    private IQueryable<VocabularyPracticeSession> SessionQuery(bool tracking = true)
    {
        var query = db.VocabularyPracticeSessions.Include(x => x.Items).ThenInclude(x => x.WrittenAttempts).AsQueryable();
        return tracking ? query : query.AsNoTracking();
    }

    private static void CompleteIfFinished(VocabularyPracticeSession session)
    {
        var selected = session.Items.Where(x => x.WrittenOrder != null).ToArray();
        if (selected.Any(x => x.WrittenAttempts.Any(a => a.Status == WrittenAssessmentStatus.Ready))
            && selected.All(x => x.WrittenSkipped || x.WrittenAttempts.Any(a => a.Status == WrittenAssessmentStatus.Ready)))
            session.Status = VocabularyPracticeStatus.Completed;
    }

    private static void EnsureNotAbandoned(VocabularyPracticeSession session)
    {
        if (session.Status == VocabularyPracticeStatus.Abandoned)
            throw new InvalidOperationException("This practice session has ended. Start a new session from Vocabulary Notes.");
    }

    private static VocabularyPracticeItem CreateItem(VocabularyNote note, int order, VocabularyPracticeSessionMode sessionMode)
    {
        var example = new[] { note.ExampleOne, note.ExampleTwo }.FirstOrDefault(x => TryBlank(x, note.SelectedText, out _));
        var question = sessionMode == VocabularyPracticeSessionMode.QuickQuiz ? ""
            : example is not null && TryBlank(example, note.SelectedText, out var blanked) ? blanked : $"Type the saved expression that means: {note.ContextualMeaning}";
        return new VocabularyPracticeItem { Id = Guid.NewGuid(), SourceNoteId = note.Id, SourceParagraphId = note.ParagraphId,
            Order = order, SelectedText = note.SelectedText, NormalizedSelection = note.NormalizedSelection,
            ContextualMeaning = note.ContextualMeaning!, SourceSentence = note.SourceSentence, SourcePage = note.SourcePage,
            QuestionSentence = question, Mode = sessionMode == VocabularyPracticeSessionMode.QuickQuiz ? VocabularyQuestionMode.Choice : VocabularyQuestionMode.Typed,
            ChoicesJson = "[]" };
    }

    private static bool TryBlank(string? sentence, string selected, out string blanked)
    {
        blanked = sentence ?? "";
        if (string.IsNullOrWhiteSpace(sentence)) return false;
        var tokens = Regex.Matches(sentence, @"[\p{L}\p{M}\p{Nd}]+(?:['’][\p{L}\p{M}\p{Nd}]+)*(?:-[\p{L}\p{M}\p{Nd}]+(?:['’][\p{L}\p{M}\p{Nd}]+)*)*", RegexOptions.CultureInvariant).Cast<Match>().ToArray();
        var count = VocabularyTargetMatcher.Words(selected).Count;
        if (count == 0) return false;
        for (var i = 0; i <= tokens.Length - count; i++)
        {
            var start = tokens[i].Index; var finish = tokens[i + count - 1].Index + tokens[i + count - 1].Length;
            var candidate = sentence[start..finish];
            if (!VocabularyTargetMatcher.ContainsTarget(candidate, selected) && !VocabularyTargetMatcher.ContainsTarget(selected, candidate)) continue;
            blanked = sentence[..start] + "_____" + sentence[finish..]; return true;
        }
        return false;
    }

    private static bool AnswerMatches(string answer, string target) => Normalize(answer) == Normalize(target)
        || VocabularyTargetMatcher.ContainsTarget(answer, target) || VocabularyTargetMatcher.ContainsTarget(target, answer);
    private static string Normalize(string value) => string.Concat(VocabularyTargetMatcher.Words(value));

    private static string CandidateKey(VocabularyNote note) => note.NormalizedSelection + "\n" + Normalize(note.ContextualMeaning ?? "");
    private static string CandidateKey(VocabularyPracticeItem item) => item.NormalizedSelection + "\n" + Normalize(item.ContextualMeaning);

    private static PracticeSummary SummarizePractice(IEnumerable<VocabularyPracticeItem> items)
    {
        var materialized = items.ToArray();
        var latestQuiz = materialized.Where(x => x.RecognitionAnsweredAt is not null)
            .OrderByDescending(x => x.RecognitionAnsweredAt).FirstOrDefault();
        var latestWritten = materialized.SelectMany(x => x.WrittenAttempts)
            .Where(x => x.Status == WrittenAssessmentStatus.Ready).OrderByDescending(x => x.UpdatedAt).FirstOrDefault();
        var latestSkip = materialized.Where(x => x.WrittenSkippedAt is not null).Max(x => x.WrittenSkippedAt);
        var outcomes = new List<(DateTimeOffset At, int Severity)>();
        if (latestQuiz?.RecognitionAnsweredAt is { } quizAt)
            outcomes.Add((quizAt, latestQuiz.RecognitionCorrect == true ? 0 : 2));
        if (latestWritten is not null)
        {
            var writtenSeverity = latestWritten.MeaningUnderstood != true || latestWritten.UsageCorrect != true
                ? 2 : latestWritten.GrammarCorrect == false ? 1 : 0;
            outcomes.Add((latestWritten.UpdatedAt, writtenSeverity));
        }
        if (latestSkip is { } skipAt) outcomes.Add((skipAt, 1));
        var latestOutcome = outcomes.OrderByDescending(x => x.At).FirstOrDefault();
        var severity = outcomes.Count == 0 ? 0 : latestOutcome.Severity;
        var lastPractised = outcomes.Count == 0 ? (DateTimeOffset?)null : latestOutcome.At;
        return new PracticeSummary(severity, lastPractised is not null, lastPractised);
    }

    private static List<PracticeCandidate> RotateCandidates(IReadOnlyList<PracticeCandidate> candidates, int count)
    {
        var needs = candidates.Where(x => x.History.NeedSeverity > 0)
            .OrderByDescending(x => x.History.NeedSeverity).ThenBy(x => x.History.LastPractisedAt).ThenBy(x => x.TieBreak).ToList();
        var rotation = candidates.Where(x => x.History.NeedSeverity == 0)
            .OrderBy(x => x.History.HasPractised).ThenBy(x => x.History.LastPractisedAt).ThenBy(x => x.TieBreak).ToList();
        var selected = new List<PracticeCandidate>(Math.Min(count, candidates.Count));
        var needIndex = 0;
        var rotationIndex = 0;
        while (selected.Count < count && selected.Count < candidates.Count)
        {
            for (var slot = 0; slot < 3 && selected.Count < count && selected.Count < candidates.Count; slot++)
            {
                var preferNeeds = slot < 2;
                PracticeCandidate? candidate = null;
                if (preferNeeds && needIndex < needs.Count) candidate = needs[needIndex++];
                else if (rotationIndex < rotation.Count) candidate = rotation[rotationIndex++];
                else if (needIndex < needs.Count) candidate = needs[needIndex++];
                if (candidate is not null) selected.Add(candidate);
            }
        }
        return selected;
    }

    private static IEnumerable<PracticeCandidate> RankCandidates(IEnumerable<PracticeCandidate> candidates) => candidates
        .OrderByDescending(x => x.History.NeedSeverity)
        .ThenBy(x => x.History.HasPractised)
        .ThenBy(x => x.History.LastPractisedAt)
        .ThenBy(x => x.TieBreak);

    private static string SelectionTieBreak(Guid requestId, string key) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{requestId:N}\n{key}")));

    private static string BatchInputHash(IEnumerable<WrittenBatchResponseRequest> responses)
    {
        var canonical = string.Join("\n", responses.OrderBy(x => x.ItemId).Select(x =>
            $"{x.ItemId:N}:{x.SubmissionId:N}:{x.Meaning.Trim()}\u001f{x.Sentence.Trim()}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static VocabularyPracticeSessionMode ParseMode(string? mode) => mode switch
    {
        null or "" or "legacy" => VocabularyPracticeSessionMode.Legacy,
        "written" => VocabularyPracticeSessionMode.Written,
        "quickQuiz" => VocabularyPracticeSessionMode.QuickQuiz,
        _ => throw new ArgumentException("Choose Write and explain or Quick quiz.")
    };

    private static string ModeName(VocabularyPracticeSessionMode mode) => mode switch
    {
        VocabularyPracticeSessionMode.QuickQuiz => "quickQuiz",
        VocabularyPracticeSessionMode.Written => "written",
        _ => "legacy"
    };

    private static PracticeSessionDto Map(VocabularyPracticeSession session, Guid? recoveryAttempt = null,
        string? recoveryToken = null, string? recoveryCode = null, string? recoveryMessage = null,
        WrittenAssessmentAiOutput? recoveryOutput = null, string? writtenBatchStatus = null, string? writtenBatchRecoveryToken = null,
        string? writtenBatchErrorCode = null, string? writtenBatchError = null, string? quizStatus = null, string? quizRecoveryToken = null,
        string? quizRecoveryCode = null, string? quizRecoveryMessage = null) =>
        new(session.Id, session.BookId, session.ScopeTitle, session.Status.ToString().ToLowerInvariant(), ModeName(session.Mode), session.RequestedCount,
            session.Items.Count, session.WrittenStartedAt, writtenBatchStatus ?? session.WrittenBatchStatus.ToString().ToLowerInvariant(),
            writtenBatchErrorCode ?? session.WrittenBatchFailureCode, writtenBatchError ?? session.WrittenBatchFailureMessage, writtenBatchRecoveryToken,
            quizStatus ?? session.QuizGenerationStatus.ToString().ToLowerInvariant(),
            quizRecoveryCode ?? session.QuizGenerationFailureCode, quizRecoveryMessage ?? session.QuizGenerationFailureMessage, quizRecoveryToken,
            session.Items.OrderBy(x => x.Order).Select(x => new PracticeItemDto(x.Id, x.Order,
                session.Mode == VocabularyPracticeSessionMode.Written || x.RecognitionAnsweredAt is not null || x.WrittenOrder is not null ? x.SelectedText : null,
                x.QuestionSentence, x.Mode.ToString().ToLowerInvariant(),
                JsonSerializer.Deserialize<string[]>(x.ChoicesJson) ?? [], x.SubmittedAnswer, x.RecognitionAnsweredAt is not null,
                x.RecognitionCorrect, x.RecognitionSkipped,
                x.RecognitionAnsweredAt is null ? null : x.RecognitionSkipped ? $"The saved answer is {x.SelectedText}. {x.ContextualMeaning}"
                    : x.RecognitionCorrect == true ? $"Yes. Here it means {x.ContextualMeaning}" : $"The saved answer is {x.SelectedText}. Here it means {x.ContextualMeaning}",
                x.RecognitionAnsweredAt is null ? null : x.ContextualMeaning, x.SourcePage,
                session.Mode == VocabularyPracticeSessionMode.Written || x.WrittenOrder is not null || x.RecognitionAnsweredAt is not null ? x.SourceSentence : null,
                x.WrittenOrder, x.WrittenSkipped,
                x.WrittenAttempts.OrderBy(a => a.Revision).Select(a => new WrittenAttemptDto(a.Id, a.Revision,
                    a.Id == recoveryAttempt ? "couldntSave" : a.Status.ToString().ToLowerInvariant(), a.MeaningAnswer, a.SentenceAnswer,
                    a.Id == recoveryAttempt ? recoveryOutput?.MeaningUnderstood : a.MeaningUnderstood, a.Id == recoveryAttempt ? recoveryOutput?.MeaningFeedback : a.MeaningFeedback,
                    a.Id == recoveryAttempt ? recoveryOutput?.UsageCorrect : a.UsageCorrect, a.Id == recoveryAttempt ? recoveryOutput?.UsageFeedback : a.UsageFeedback,
                    a.Id == recoveryAttempt ? recoveryOutput?.GrammarCorrect : a.GrammarCorrect, a.Id == recoveryAttempt ? recoveryOutput?.GrammarFeedback : a.GrammarFeedback,
                    a.Id == recoveryAttempt ? recoveryOutput?.SuggestedCorrection : a.SuggestedCorrection,
                    a.Id == recoveryAttempt ? recoveryCode : a.FailureCode, a.Id == recoveryAttempt ? recoveryMessage : a.FailureMessage,
                    a.Id == recoveryAttempt ? recoveryToken : null, a.UpdatedAt)).ToArray())).ToArray(), session.UpdatedAt);

    private sealed record WrittenRecovery(Guid OwnerId, Guid BookId, Guid SessionId, Guid ItemId, Guid AttemptId,
        WrittenAssessmentAiOutput Output, DateTimeOffset ExpiresAt);
    private sealed record WrittenBatchRecovery(Guid OwnerId, Guid BookId, Guid SessionId, Guid BatchId, string InputHash,
        IReadOnlyDictionary<Guid, Guid> AttemptIds, IReadOnlyDictionary<Guid, WrittenAssessmentAiOutput> Outputs, DateTimeOffset ExpiresAt);
    private sealed record QuizRecovery(Guid OwnerId, Guid BookId, Guid SessionId, Guid AttemptId,
        QuizGenerationAiOutput Output, DateTimeOffset ExpiresAt);
    private sealed record PracticeSummary(int NeedSeverity, bool HasPractised, DateTimeOffset? LastPractisedAt)
    {
        public static readonly PracticeSummary Unpractised = new(0, false, null);
    }
    private sealed record PracticeCandidate(VocabularyNote Note, string Key, PracticeSummary History, string TieBreak);
    private sealed record ResolvedPracticeScope(int? StartReadingOrder, int? EndReadingOrder, Guid? StartParagraphId,
        Guid? EndParagraphId, string Title);
}

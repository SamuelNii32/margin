using System.Diagnostics;
using System.Text.Json;
using Margin.Api.Ai;
using Margin.Api.Configuration;
using Margin.Api.Data;
using Margin.Api.Domain;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Margin.Api.Vocabulary;

public sealed class VocabularyService(
    MarginDbContext db,
    IAiClient ai,
    IDataProtectionProvider dataProtection,
    IOptions<AiOptions> configured,
    TimeProvider clock,
    ILogger<VocabularyService> logger)
{
    private readonly AiOptions options = configured.Value;
    private readonly IDataProtector recoveryProtector = dataProtection.CreateProtector("Margin.Vocabulary.SaveRecovery.v1");

    public async Task<VocabularyLookupDto> ExplainAsync(
        Guid ownerId,
        Guid bookId,
        ExplainVocabularyRequest request,
        CancellationToken cancellationToken)
    {
        var source = await LoadSourceAsync(ownerId, bookId, request.ParagraphId, request.StartOffset, request.EndOffset, request.SelectedText, cancellationToken);
        var existing = await FindOccurrenceAsync(ownerId, bookId, source, cancellationToken);
        if (existing is not null) return await ExistingStateAsync(existing, source.OriginalSentence, cancellationToken);
        if (!ai.IsConfigured) throw new VocabularyProviderUnavailableException(
            "AI explanations are not configured yet.", source.OriginalSentence, source.Paragraph.PageNumber);

        var now = clock.GetUtcNow();
        var note = new VocabularyNote
        {
            Id = Guid.NewGuid(), OwnerId = ownerId, BookId = bookId, ParagraphId = source.Paragraph.Id,
            StartOffset = source.StartOffset, EndOffset = source.EndOffset, SelectedText = source.SelectedText,
            NormalizedSelection = VocabularySourceContext.NormalizeSelection(source.SelectedText),
            SourceSentence = source.OriginalSentence, SourceContextHash = source.ContextHash, SourcePage = source.Paragraph.PageNumber,
            Status = VocabularyGenerationStatus.Generating, AttemptId = Guid.NewGuid(),
            LeaseExpiresAt = now.AddMinutes(Math.Clamp(options.ReservationMinutes, 1, 15)), AttemptCount = 1,
            ProviderLabel = ai.ProviderLabel, Model = ai.Model, CreatedAt = now, UpdatedAt = now
        };
        db.VocabularyNotes.Add(note);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            existing = await FindOccurrenceAsync(ownerId, bookId, source, cancellationToken);
            if (existing is null) throw;
            return await ExistingStateAsync(existing, source.OriginalSentence, cancellationToken);
        }

        return await GenerateAsync(note, source, cancellationToken);
    }

    public async Task<VocabularyLookupDto?> GetStatusAsync(Guid ownerId, Guid bookId, Guid lookupId, CancellationToken cancellationToken)
    {
        var note = await db.VocabularyNotes.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == lookupId && x.BookId == bookId && x.OwnerId == ownerId, cancellationToken);
        return note is null ? null : await ExistingStateAsync(note, note.SourceSentence, cancellationToken);
    }

    public async Task<VocabularyLookupDto?> RetryGenerationAsync(Guid ownerId, Guid bookId, Guid lookupId, CancellationToken cancellationToken)
    {
        var note = await db.VocabularyNotes.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == lookupId && x.BookId == bookId && x.OwnerId == ownerId, cancellationToken);
        if (note is null) return null;
        if (note.Status == VocabularyGenerationStatus.Ready) return Saved(note, await MapNoteAsync(note, cancellationToken), true);
        var now = clock.GetUtcNow();
        if (note.Status == VocabularyGenerationStatus.Generating && note.LeaseExpiresAt > now)
            return Pending(note);
        if (!ai.IsConfigured) throw new VocabularyProviderUnavailableException(
            "AI explanations are not configured yet.", note.SourceSentence, note.SourcePage);

        VocabularySource source;
        try { source = await LoadSourceAsync(ownerId, bookId, note.ParagraphId, note.StartOffset, note.EndOffset, note.SelectedText, cancellationToken); }
        catch (ArgumentException exception) { return Failed(note, "source_changed", exception.Message); }
        if (!string.Equals(source.ContextHash, note.SourceContextHash, StringComparison.Ordinal))
            return Failed(note, "source_changed", "The stored source context has changed. Select the expression again.");

        var attemptId = Guid.NewGuid();
        db.VocabularyNotes.Attach(note);
        note.Status = VocabularyGenerationStatus.Generating;
        note.AttemptId = attemptId;
        note.LeaseExpiresAt = now.AddMinutes(Math.Clamp(options.ReservationMinutes, 1, 15));
        note.FailureCode = null;
        note.FailureMessage = null;
        note.ProviderLabel = ai.ProviderLabel;
        note.Model = ai.Model;
        note.AttemptCount++;
        note.UpdatedAt = now;
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            var current = await db.VocabularyNotes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == note.Id, cancellationToken);
            return current is null ? null : await ExistingStateAsync(current, current.SourceSentence, cancellationToken);
        }
        return await GenerateAsync(note, source, cancellationToken);
    }

    public async Task<VocabularyLookupDto?> RetrySaveAsync(Guid ownerId, Guid bookId, string protectedPayload, CancellationToken cancellationToken)
    {
        SaveRecoveryPayload payload;
        try { payload = JsonSerializer.Deserialize<SaveRecoveryPayload>(recoveryProtector.Unprotect(protectedPayload))!; }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ArgumentException("The save-recovery link is invalid or has expired.");
        }
        if (payload is null || payload.OwnerId != ownerId || payload.BookId != bookId || payload.ExpiresAt < clock.GetUtcNow())
            throw new ArgumentException("The save-recovery link is invalid or has expired.");

        var note = await db.VocabularyNotes.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == payload.LookupId && x.OwnerId == ownerId && x.BookId == bookId, cancellationToken);
        if (note is null) return null;
        if (note.Status == VocabularyGenerationStatus.Ready)
            return Saved(note, await MapNoteAsync(note, cancellationToken), true);
        if (note.AttemptId != payload.AttemptId || note.ParagraphId != payload.ParagraphId
            || note.StartOffset != payload.StartOffset || note.EndOffset != payload.EndOffset
            || !string.Equals(note.SourceContextHash, payload.SourceContextHash, StringComparison.Ordinal))
            return Failed(note, "generation_superseded", "A newer generation attempt replaced this result.");

        try
        {
            var source = await LoadSourceAsync(ownerId, bookId, note.ParagraphId, note.StartOffset, note.EndOffset, note.SelectedText, cancellationToken);
            if (!string.Equals(source.ContextHash, payload.SourceContextHash, StringComparison.Ordinal))
                return Failed(note, "source_changed", "The stored source context has changed. Select the expression again.");
        }
        catch (ArgumentException exception) { return Failed(note, "source_changed", exception.Message); }

        return await PersistValidatedAsync(note, payload.Output, cancellationToken);
    }

    public async Task<IReadOnlyList<VocabularyNoteDto>?> ListAsync(Guid ownerId, Guid bookId, CancellationToken cancellationToken)
    {
        var book = await db.Books.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bookId && x.OwnerId == ownerId, cancellationToken);
        if (book is null) return null;
        var notes = await db.VocabularyNotes.AsNoTracking().Where(x => x.BookId == bookId && x.OwnerId == ownerId && x.Status == VocabularyGenerationStatus.Ready)
            .ToListAsync(cancellationToken);
        return await MapNotesAsync(book, notes, cancellationToken);
    }

    public Task<int> DeleteAsync(Guid ownerId, Guid bookId, Guid noteId, CancellationToken cancellationToken) =>
        db.VocabularyNotes.Where(x => x.Id == noteId && x.BookId == bookId && x.OwnerId == ownerId && x.Status == VocabularyGenerationStatus.Ready)
            .ExecuteDeleteAsync(cancellationToken);

    private async Task<VocabularyLookupDto> GenerateAsync(VocabularyNote note, VocabularySource source, CancellationToken requestCancellation)
    {
        var stopwatch = Stopwatch.StartNew();
        VocabularyAiOutput output;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 5, 90)));
            var raw = await ai.CompleteStructuredAsync("vocabulary_explanation",
                new VocabularyAiInput(source.SelectedText, source.OriginalSentence, source.SurroundingContext), timeout.Token);
            output = VocabularyExplanationValidator.Parse(raw, source.SelectedText, source.OriginalSentence);
        }
        catch (AiProviderException exception)
        {
            await MarkFailedAsync(note, exception.Code, exception.Message, requestCancellation);
            logger.LogWarning("Vocabulary generation failed. lookup={LookupId} attempt={AttemptId} provider={Provider} model={Model} code={Code} elapsedMs={ElapsedMs}",
                note.Id, note.AttemptId, ai.ProviderLabel, ai.Model, exception.Code, stopwatch.ElapsedMilliseconds);
            return Failed(note, exception.Code, exception.Message);
        }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested)
        {
            const string message = "The explanation took too long. The provider may still have received the request.";
            await MarkFailedAsync(note, "ai_timeout", message, CancellationToken.None);
            return Failed(note, "ai_timeout", message);
        }
        catch (InvalidDataException exception)
        {
            await MarkFailedAsync(note, "ai_malformed_output", exception.Message, requestCancellation);
            return Failed(note, "ai_malformed_output", exception.Message);
        }

        if (output.Status == "insufficientContext")
        {
            var message = output.Reason ?? "The stored context is not sufficient to explain this selection reliably.";
            await MarkFailedAsync(note, "insufficient_context", message, requestCancellation);
            return Failed(note, "insufficient_context", message);
        }

        logger.LogInformation("Vocabulary generation completed. lookup={LookupId} attempt={AttemptId} provider={Provider} model={Model} elapsedMs={ElapsedMs}",
            note.Id, note.AttemptId, ai.ProviderLabel, ai.Model, stopwatch.ElapsedMilliseconds);
        return await PersistValidatedAsync(note, output, requestCancellation);
    }

    private async Task<VocabularyLookupDto> PersistValidatedAsync(VocabularyNote note, VocabularyAiOutput output, CancellationToken cancellationToken)
    {
        Exception? lastFailure = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var now = clock.GetUtcNow();
                var changed = await db.VocabularyNotes
                    .Where(x => x.Id == note.Id && x.OwnerId == note.OwnerId && x.BookId == note.BookId
                        && x.AttemptId == note.AttemptId && x.Status == VocabularyGenerationStatus.Generating)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.Status, VocabularyGenerationStatus.Ready)
                        .SetProperty(x => x.ContextualMeaning, output.ContextualMeaning)
                        .SetProperty(x => x.PlainEnglishExplanation, output.PlainEnglishExplanation)
                        .SetProperty(x => x.ExampleOne, output.Examples[0])
                        .SetProperty(x => x.ExampleTwo, output.Examples[1])
                        .SetProperty(x => x.FailureCode, (string?)null)
                        .SetProperty(x => x.FailureMessage, (string?)null)
                        .SetProperty(x => x.UpdatedAt, now), cancellationToken);
                if (changed == 1)
                {
                    var saved = await db.VocabularyNotes.AsNoTracking().SingleAsync(x => x.Id == note.Id, cancellationToken);
                    return Saved(saved, await MapNoteAsync(saved, cancellationToken));
                }
                var current = await db.VocabularyNotes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == note.Id, cancellationToken);
                if (current?.Status == VocabularyGenerationStatus.Ready && current.AttemptId == note.AttemptId)
                    return Saved(current, await MapNoteAsync(current, cancellationToken), true);
                return Failed(note, "generation_superseded", "This result was replaced or its source was removed before it could be saved.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                lastFailure = exception;
                try
                {
                    var current = await db.VocabularyNotes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == note.Id, cancellationToken);
                    if (current?.Status == VocabularyGenerationStatus.Ready && current.AttemptId == note.AttemptId)
                        return Saved(current, await MapNoteAsync(current, cancellationToken), true);
                    if (current is null || current.AttemptId != note.AttemptId)
                        return Failed(note, "generation_superseded", "This result was replaced or its source was removed before it could be saved.");
                }
                catch (Exception checkFailure) when (checkFailure is not OperationCanceledException) { lastFailure = checkFailure; }
                if (attempt < 2) await Task.Delay(TimeSpan.FromMilliseconds(75 * (attempt + 1)), cancellationToken);
            }
        }

        logger.LogWarning(lastFailure, "A validated vocabulary result could not be persisted. lookup={LookupId} attempt={AttemptId}", note.Id, note.AttemptId);
        var expiresAt = clock.GetUtcNow().AddMinutes(Math.Clamp(options.SaveRecoveryMinutes, 5, 60));
        var payload = new SaveRecoveryPayload(note.OwnerId, note.BookId, note.Id, note.AttemptId, note.ParagraphId,
            note.StartOffset, note.EndOffset, note.SourceContextHash, output, expiresAt);
        return new VocabularyLookupDto("couldntSave", note.Id, note.AttemptId, note.SourceSentence, null,
            new VocabularyExplanationDto(output.ContextualMeaning!, output.PlainEnglishExplanation!, output.Examples, note.SourcePage),
            "database_save_failed", "The explanation was generated, but couldn’t be saved.",
            recoveryProtector.Protect(JsonSerializer.Serialize(payload)), expiresAt);
    }

    private async Task MarkFailedAsync(VocabularyNote note, string code, string message, CancellationToken cancellationToken)
    {
        try
        {
            await db.VocabularyNotes.Where(x => x.Id == note.Id && x.AttemptId == note.AttemptId && x.Status == VocabularyGenerationStatus.Generating)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, VocabularyGenerationStatus.Failed)
                    .SetProperty(x => x.FailureCode, code)
                    .SetProperty(x => x.FailureMessage, message.Length <= 500 ? message : message[..500])
                    .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), cancellationToken);
            note.Status = VocabularyGenerationStatus.Failed; note.FailureCode = code; note.FailureMessage = message;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not persist vocabulary generation failure. lookup={LookupId} attempt={AttemptId}", note.Id, note.AttemptId);
        }
    }

    private async Task<VocabularySource> LoadSourceAsync(Guid ownerId, Guid bookId, Guid paragraphId, int start, int end, string selected, CancellationToken cancellationToken)
    {
        var ready = await db.Books.AsNoTracking().AnyAsync(x => x.Id == bookId && x.OwnerId == ownerId && x.ProcessingStatus == ProcessingStatus.Ready, cancellationToken);
        if (!ready) throw new KeyNotFoundException("The ready book was not found.");
        var paragraphs = await db.Paragraphs.AsNoTracking().Where(x => x.BookId == bookId).OrderBy(x => x.ReadingOrder).ToListAsync(cancellationToken);
        return VocabularySourceContext.Create(paragraphs, paragraphId, start, end, selected);
    }

    private Task<VocabularyNote?> FindOccurrenceAsync(Guid ownerId, Guid bookId, VocabularySource source, CancellationToken cancellationToken) =>
        db.VocabularyNotes.AsNoTracking().SingleOrDefaultAsync(x => x.OwnerId == ownerId && x.BookId == bookId
            && x.ParagraphId == source.Paragraph.Id && x.StartOffset == source.StartOffset && x.EndOffset == source.EndOffset
            && x.SourceContextHash == source.ContextHash, cancellationToken);

    private async Task<VocabularyLookupDto> ExistingStateAsync(VocabularyNote note, string sentence, CancellationToken cancellationToken)
    {
        if (note.Status == VocabularyGenerationStatus.Ready)
            return Saved(note, await MapNoteAsync(note, cancellationToken), true);
        if (note.Status == VocabularyGenerationStatus.Generating && note.LeaseExpiresAt > clock.GetUtcNow()) return Pending(note);
        if (note.Status == VocabularyGenerationStatus.Generating)
            return Failed(note, "generation_abandoned", "The earlier request did not finish. Try again to start a new generation attempt.");
        return Failed(note, note.FailureCode ?? "generation_failed", note.FailureMessage ?? "The explanation could not be generated.");
    }

    private static VocabularyLookupDto Pending(VocabularyNote note) =>
        new("pending", note.Id, note.AttemptId, note.SourceSentence, RetryAfter: note.LeaseExpiresAt);
    private static VocabularyLookupDto Failed(VocabularyNote note, string code, string message) =>
        new("failed", note.Id, note.AttemptId, note.SourceSentence, ErrorCode: code, Error: message);
    private static VocabularyLookupDto Saved(VocabularyNote note, VocabularyNoteDto mapped, bool cacheHit = false) =>
        new("saved", note.Id, note.AttemptId, note.SourceSentence, mapped,
            new VocabularyExplanationDto(mapped.ContextualMeaning, mapped.PlainEnglishExplanation, mapped.Examples, mapped.SourcePage), CacheHit: cacheHit);

    private async Task<VocabularyNoteDto> MapNoteAsync(VocabularyNote note, CancellationToken cancellationToken)
    {
        var book = await db.Books.AsNoTracking().SingleAsync(x => x.Id == note.BookId && x.OwnerId == note.OwnerId, cancellationToken);
        return (await MapNotesAsync(book, [note], cancellationToken)).Single();
    }

    private async Task<IReadOnlyList<VocabularyNoteDto>> MapNotesAsync(Book book, IReadOnlyList<VocabularyNote> notes, CancellationToken cancellationToken)
    {
        var paragraphs = await db.Paragraphs.AsNoTracking().Where(x => x.BookId == book.Id).ToDictionaryAsync(x => x.Id, cancellationToken);
        var chapters = await db.Chapters.AsNoTracking().Where(x => x.BookId == book.Id).OrderBy(x => x.Order).ToListAsync(cancellationToken);
        var result = new List<VocabularyNoteDto>();
        foreach (var note in notes)
        {
            paragraphs.TryGetValue(note.ParagraphId, out var paragraph);
            var readingOrder = paragraph?.ReadingOrder ?? int.MaxValue;
            var section = chapters.FirstOrDefault(x => readingOrder >= x.StartReadingOrder && readingOrder <= x.EndReadingOrder);
            var title = section?.Title ?? "Source unavailable";
            if (book.ContentsOrigin == ContentsOrigin.Continuous) title = "Continuous reading";
            result.Add(new VocabularyNoteDto(note.Id, note.BookId, note.ParagraphId, note.StartOffset, note.EndOffset,
                note.SelectedText, note.SourceSentence, note.ContextualMeaning!, note.PlainEnglishExplanation!,
                [note.ExampleOne!, note.ExampleTwo!], paragraph?.PageNumber ?? note.SourcePage, section?.Id, title,
                section?.Kind ?? ReadingSectionKind.Chapter, book.ContentsOrigin, section?.Order ?? int.MaxValue,
                readingOrder, note.CreatedAt));
        }
        return result.OrderBy(x => x.SectionOrder).ThenBy(x => x.ReadingOrder).ThenBy(x => x.StartOffset).ToList();
    }

    private sealed record SaveRecoveryPayload(Guid OwnerId, Guid BookId, Guid LookupId, Guid AttemptId, Guid ParagraphId,
        int StartOffset, int EndOffset, string SourceContextHash, VocabularyAiOutput Output, DateTimeOffset ExpiresAt);
}

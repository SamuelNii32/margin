using Margin.Api.Domain;

namespace Margin.Api.Vocabulary;

public sealed record ExplainVocabularyRequest(Guid ParagraphId, int StartOffset, int EndOffset, string SelectedText);
public sealed record RetrySaveVocabularyRequest(string RecoveryToken);

public sealed record VocabularyNoteDto(
    Guid Id,
    Guid BookId,
    Guid ParagraphId,
    int StartOffset,
    int EndOffset,
    string SelectedText,
    string OriginalSentence,
    string ContextualMeaning,
    string PlainEnglishExplanation,
    IReadOnlyList<string> Examples,
    int SourcePage,
    Guid? SectionId,
    string SectionTitle,
    ReadingSectionKind SectionKind,
    ContentsOrigin ContentsOrigin,
    int SectionOrder,
    int ReadingOrder,
    DateTimeOffset CreatedAt);

public sealed record VocabularyExplanationDto(
    string ContextualMeaning,
    string PlainEnglishExplanation,
    IReadOnlyList<string> Examples,
    int SourcePage);

public sealed record VocabularyLookupDto(
    string State,
    Guid LookupId,
    Guid AttemptId,
    string OriginalSentence,
    VocabularyNoteDto? Note = null,
    VocabularyExplanationDto? Explanation = null,
    string? ErrorCode = null,
    string? Error = null,
    string? RecoveryToken = null,
    DateTimeOffset? RetryAfter = null,
    bool CacheHit = false);

public sealed record VocabularyAiInput(string SelectedText, string OriginalSentence, string SurroundingContext);
public sealed record VocabularyAiOutput(string Status, string? ContextualMeaning, string? PlainEnglishExplanation, IReadOnlyList<string> Examples, string? Reason);

public sealed class VocabularyProviderUnavailableException(string message, string originalSentence, int sourcePage)
    : Exception(message)
{
    public string Code => "ai_not_configured";
    public string OriginalSentence { get; } = originalSentence;
    public int SourcePage { get; } = sourcePage;
}

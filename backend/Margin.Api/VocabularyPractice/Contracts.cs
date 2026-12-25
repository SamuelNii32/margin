namespace Margin.Api.VocabularyPractice;

public sealed record PracticeScopeRequest(Guid? SectionId = null, Guid? StartSectionId = null, Guid? EndSectionId = null);
public sealed record PracticeEligibilityDto(int EligibleCount, string ScopeTitle);
public sealed record StartPracticeRequest(Guid? SectionId, int Count, Guid RequestId, string? Mode = null,
    Guid? StartSectionId = null, Guid? EndSectionId = null);
public sealed record ReplacePracticeRequest(Guid PreviousSessionId, Guid? SectionId, int Count, Guid RequestId, string? Mode = null,
    Guid? StartSectionId = null, Guid? EndSectionId = null);
public sealed record SubmitRecognitionRequest(string? Answer, bool NotSure, Guid SubmissionId);
public sealed record StartWrittenRequest(Guid RequestId);
public sealed record SubmitWrittenRequest(string Meaning, string Sentence, Guid SubmissionId);
public sealed record WrittenBatchResponseRequest(Guid ItemId, Guid SubmissionId, string Meaning, string Sentence);
public sealed record SubmitWrittenBatchRequest(Guid BatchId, IReadOnlyList<WrittenBatchResponseRequest> Responses);
public sealed record SkipWrittenRequest(Guid SubmissionId);
public sealed record RetryWrittenSaveRequest(string RecoveryToken);
public sealed record RetryWrittenBatchSaveRequest(string RecoveryToken);
public sealed record RetryQuizSaveRequest(string RecoveryToken);
public sealed record WrittenAttemptDto(Guid Id, int Revision, string Status, string MeaningAnswer, string SentenceAnswer,
    bool? MeaningUnderstood, string? MeaningFeedback, bool? UsageCorrect, string? UsageFeedback,
    bool? GrammarCorrect, string? GrammarFeedback, string? SuggestedCorrection,
    string? ErrorCode, string? ErrorMessage, string? RecoveryToken, DateTimeOffset UpdatedAt);
public sealed record PracticeItemDto(Guid Id, int Order, string? SelectedText, string QuestionSentence, string Mode,
    IReadOnlyList<string> Choices, string? SubmittedAnswer, bool Answered, bool? Correct, bool Skipped,
    string? AnswerExplanation, string? ContextualMeaning, int SourcePage, string? SourceSentence,
    int? WrittenOrder, bool WrittenSkipped, IReadOnlyList<WrittenAttemptDto> WrittenAttempts);
public sealed record PracticeSessionDto(Guid Id, Guid BookId, string ScopeTitle, string Status, string Mode, int RequestedCount,
    int EligibleCount, DateTimeOffset? WrittenStartedAt, string WrittenBatchStatus, string? WrittenBatchErrorCode,
    string? WrittenBatchError, string? WrittenBatchRecoveryToken, string QuizGenerationStatus, string? QuizGenerationErrorCode,
    string? QuizGenerationError, string? QuizRecoveryToken, IReadOnlyList<PracticeItemDto> Items, DateTimeOffset UpdatedAt);

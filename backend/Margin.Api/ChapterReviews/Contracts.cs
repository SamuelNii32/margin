using Margin.Api.Domain;

namespace Margin.Api.ChapterReviews;

public sealed record StartChapterReviewRequest(Guid RequestId);
public sealed record RetryChapterReviewSaveRequest(string RecoveryToken);
public sealed record SaveReviewDraftRequest(string Text);
public sealed record SubmitReviewAnswerRequest(string Text, Guid SubmissionId);
public sealed record ReviewBatchResponseRequest(string Kind, Guid? QuestionId, string Text, Guid SubmissionId, int? BaseRevision = null);
public sealed record SubmitReviewBatchRequest(Guid RequestId, IReadOnlyList<ReviewBatchResponseRequest> Responses);
public sealed record ExplainReviewFeedbackRequest(Guid RequestId);
public sealed record RetryReviewBatchSaveRequest(string RecoveryToken);
public sealed record ReviewCorrectionDto(string Original, string Correction, string? Explanation, int? StartOffset, int? EndOffset);
public sealed record ReviewWordingSuggestionDto(string Original, string Suggestion);
public sealed record ReviewWritingFeedbackDto(IReadOnlyList<ReviewCorrectionDto> Spelling, IReadOnlyList<ReviewCorrectionDto> GrammarCorrections, string? Grammar,
    IReadOnlyList<ReviewWordingSuggestionDto> UnclearWording, bool IsStructured, string Availability, bool GrammarFeedbackAvailable);
public sealed record ReviewFeedbackDto(string Status, string UnderstandingFeedback, ReviewWritingFeedbackDto Writing,
    IReadOnlyList<int> SourcePages, string? Explanation)
{
    // Retain the historical response member for older deployed frontends while the structured writer UI rolls out.
    public string GrammarFeedback => Writing.Grammar ?? "";
}
public sealed record ReviewQuestionDto(Guid Id, int Order, string Prompt, string? Draft, string? SubmittedText, int? Revision, ReviewFeedbackDto? Feedback);
public sealed record ReviewSummaryDto(string Prompt, string? Draft, string? SubmittedText, int? Revision, ReviewFeedbackDto? Feedback);
public sealed record ChapterReviewDto(Guid Id, Guid BookId, Guid ChapterId, string SectionTitle, string Status, string GenerationStatus,
    string? GenerationFailureCode, string? GenerationFailure, string? GenerationRecoveryToken,
    string? BatchFailureCode, string? BatchFailure, string? BatchRecoveryToken,
    IReadOnlyList<ReviewQuestionDto> Questions, ReviewSummaryDto Summary, bool CanContinueAnyway, DateTimeOffset UpdatedAt);

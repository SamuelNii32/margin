using Margin.Api.Domain;

namespace Margin.Api.ChapterReviews;

public sealed record StartChapterReviewRequest(Guid RequestId);
public sealed record RetryChapterReviewSaveRequest(string RecoveryToken);
public sealed record SaveReviewDraftRequest(string Text);
public sealed record SubmitReviewAnswerRequest(string Text, Guid SubmissionId);
public sealed record ReviewBatchResponseRequest(string Kind, Guid? QuestionId, string Text, Guid SubmissionId);
public sealed record SubmitReviewBatchRequest(Guid RequestId, IReadOnlyList<ReviewBatchResponseRequest> Responses);
public sealed record ExplainReviewFeedbackRequest(Guid RequestId);
public sealed record RetryReviewBatchSaveRequest(string RecoveryToken);
public sealed record ReviewFeedbackDto(string Status, string UnderstandingFeedback, string GrammarFeedback, IReadOnlyList<int> SourcePages, string? Explanation);
public sealed record ReviewQuestionDto(Guid Id, int Order, string Prompt, string? Draft, string? SubmittedText, int? Revision, ReviewFeedbackDto? Feedback);
public sealed record ReviewSummaryDto(string Prompt, string? Draft, string? SubmittedText, int? Revision, ReviewFeedbackDto? Feedback);
public sealed record ChapterReviewDto(Guid Id, Guid BookId, Guid ChapterId, string SectionTitle, string Status, string GenerationStatus,
    string? GenerationFailureCode, string? GenerationFailure, string? GenerationRecoveryToken,
    string? BatchFailureCode, string? BatchFailure, string? BatchRecoveryToken,
    IReadOnlyList<ReviewQuestionDto> Questions, ReviewSummaryDto Summary, bool CanContinueAnyway, DateTimeOffset UpdatedAt);

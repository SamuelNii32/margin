namespace Margin.Api.Domain;

public enum ProcessingStatus
{
    Pending,
    Processing,
    Ready,
    Failed
}

public enum ReadingSectionKind
{
    FrontMatter,
    Part,
    Chapter,
    BackMatter
}

public enum ContentsOrigin
{
    Unconfirmed,
    Detected,
    Manual,
    AppCreated,
    Continuous
}

public enum VocabularyGenerationStatus
{
    Generating,
    Ready,
    Failed
}

public enum VocabularyPracticeStatus { Recognition, Written, Completed, Abandoned }
public enum VocabularyQuestionMode { Choice, Typed }
public enum WrittenAssessmentStatus { Pending, Ready, Failed }
public enum WrittenBatchStatus { NotStarted, Pending, Ready, Failed }
public enum VocabularyPracticeSessionMode { Legacy, Written, QuickQuiz }
public enum QuizGenerationStatus { NotRequired, Pending, Ready, Failed }
public enum ChapterReviewStatus { InProgress, Completed, NeedsRevisit, Failed }
public enum ChapterReviewGenerationStatus { Pending, Ready, Failed }
public enum ChapterReviewAnswerStatus { Understood = 0, NeedsRevision = 1, PartiallyUnderstood = 2 }

public sealed class Book
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public required string Title { get; set; }
    public required string OriginalFileName { get; set; }
    public required string StorageKey { get; set; }
    public long FileSizeBytes { get; set; }
    public int PageCount { get; set; }
    public ProcessingStatus ProcessingStatus { get; set; } = ProcessingStatus.Pending;
    public string? ProcessingError { get; set; }
    public DateTimeOffset? ProcessingStartedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public bool HasCustomReadingMap { get; set; }
    public ContentsOrigin ContentsOrigin { get; set; } = ContentsOrigin.Unconfirmed;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<Paragraph> Paragraphs { get; set; } = [];
    public List<Chapter> Chapters { get; set; } = [];
}

public sealed class Paragraph
{
    public Guid Id { get; set; }
    public Guid BookId { get; set; }
    public Book Book { get; set; } = null!;
    public int ReadingOrder { get; set; }
    public int PageNumber { get; set; }
    public int PageParagraphIndex { get; set; }
    public required string Text { get; set; }
}

public sealed class Chapter
{
    public Guid Id { get; set; }
    public Guid BookId { get; set; }
    public Book Book { get; set; } = null!;
    public int Order { get; set; }
    public required string Title { get; set; }
    public bool IsFrontMatter { get; set; }
    public ReadingSectionKind Kind { get; set; } = ReadingSectionKind.Chapter;
    public int HierarchyLevel { get; set; }
    public string? ParentSectionTitle { get; set; }
    public Guid StartParagraphId { get; set; }
    public int StartReadingOrder { get; set; }
    public int EndReadingOrder { get; set; }
}

public sealed class ReadingPosition
{
    public Guid BookId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid ParagraphId { get; set; }
    public int TextOffset { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ChapterReview
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid BookId { get; set; }
    public Book Book { get; set; } = null!;
    // Snapshot identity is deliberately not a foreign key: contents replacement must retain history.
    public Guid ChapterSnapshotId { get; set; }
    public Guid StartParagraphId { get; set; }
    public Guid EndParagraphId { get; set; }
    public required string SectionTitle { get; set; }
    public int StartReadingOrder { get; set; }
    public int EndReadingOrder { get; set; }
    public required string ContentFingerprint { get; set; }
    public ChapterReviewStatus Status { get; set; } = ChapterReviewStatus.InProgress;
    // NeedsRevisit is assessed before the learner chooses whether to continue.
    // Keep that distinction persisted so the reader gate cannot unlock early.
    public bool ProgressionGranted { get; set; }
    public ChapterReviewGenerationStatus GenerationStatus { get; set; } = ChapterReviewGenerationStatus.Pending;
    public Guid? GenerationAttemptId { get; set; }
    public string? GenerationFailureCode { get; set; }
    public string? GenerationFailure { get; set; }
    public string? GenerationRecoveryToken { get; set; }
    public required string SummaryPrompt { get; set; }
    public required string SummaryGuide { get; set; }
    public string? SummaryDraft { get; set; }
    public Guid? SummaryAssessmentAttemptId { get; set; }
    public string? SummaryAssessmentInputHash { get; set; }
    public DateTimeOffset? SummaryAssessmentLeaseExpiresAt { get; set; }
    public string? LastSummaryAssessedInputHash { get; set; }
    public Guid? BatchAssessmentAttemptId { get; set; }
    public string? BatchAssessmentInputHash { get; set; }
    public DateTimeOffset? BatchAssessmentLeaseExpiresAt { get; set; }
    public string? BatchAssessmentRecoveryToken { get; set; }
    public string? BatchAssessmentFailureCode { get; set; }
    public string? BatchAssessmentFailureMessage { get; set; }
    public List<ChapterReviewQuestion> Questions { get; set; } = [];
    public List<ChapterReviewSummaryAttempt> SummaryAttempts { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ChapterReviewQuestion
{
    public Guid Id { get; set; }
    public Guid ReviewId { get; set; }
    public ChapterReview Review { get; set; } = null!;
    public int Order { get; set; }
    public required string Prompt { get; set; }
    public required string AnswerGuide { get; set; }
    public required string SourceParagraphIdsJson { get; set; }
    public string? DraftAnswer { get; set; }
    public Guid? AssessmentAttemptId { get; set; }
    public string? AssessmentInputHash { get; set; }
    public DateTimeOffset? AssessmentLeaseExpiresAt { get; set; }
    public string? LastAssessedInputHash { get; set; }
    public List<ChapterReviewAnswer> Answers { get; set; } = [];
}

public sealed class ChapterReviewAnswer
{
    public Guid Id { get; set; }
    public Guid QuestionId { get; set; }
    public ChapterReviewQuestion Question { get; set; } = null!;
    public int Revision { get; set; }
    public required string Response { get; set; }
    public ChapterReviewAnswerStatus UnderstandingStatus { get; set; }
    public required string UnderstandingFeedback { get; set; }
    public required string GrammarFeedback { get; set; }
    public string? WritingCorrectionsJson { get; set; }
    public required string SourceParagraphIdsJson { get; set; }
    public Guid? ExplanationAttemptId { get; set; }
    public string? ExplanationInputHash { get; set; }
    public DateTimeOffset? ExplanationLeaseExpiresAt { get; set; }
    public string? FeedbackExplanation { get; set; }
    public string? FeedbackExplanationVersionHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChapterReviewSummaryAttempt
{
    public Guid Id { get; set; }
    public Guid ReviewId { get; set; }
    public ChapterReview Review { get; set; } = null!;
    public int Revision { get; set; }
    public required string Response { get; set; }
    public ChapterReviewAnswerStatus UnderstandingStatus { get; set; }
    public required string UnderstandingFeedback { get; set; }
    public required string GrammarFeedback { get; set; }
    public string? WritingCorrectionsJson { get; set; }
    public required string SourceParagraphIdsJson { get; set; }
    public Guid? ExplanationAttemptId { get; set; }
    public string? ExplanationInputHash { get; set; }
    public DateTimeOffset? ExplanationLeaseExpiresAt { get; set; }
    public string? FeedbackExplanation { get; set; }
    public string? FeedbackExplanationVersionHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class VocabularyNote
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid BookId { get; set; }
    public Book Book { get; set; } = null!;
    public Guid ParagraphId { get; set; }
    public int StartOffset { get; set; }
    public int EndOffset { get; set; }
    public required string SelectedText { get; set; }
    public required string NormalizedSelection { get; set; }
    public required string SourceSentence { get; set; }
    public required string SourceContextHash { get; set; }
    public int SourcePage { get; set; }
    public VocabularyGenerationStatus Status { get; set; } = VocabularyGenerationStatus.Generating;
    public Guid AttemptId { get; set; }
    public DateTimeOffset LeaseExpiresAt { get; set; }
    public string? ContextualMeaning { get; set; }
    public string? PlainEnglishExplanation { get; set; }
    public string? ExampleOne { get; set; }
    public string? ExampleTwo { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureMessage { get; set; }
    public string? ProviderLabel { get; set; }
    public string? Model { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class AiDailyCallUsage
{
    public DateOnly DateUtc { get; set; }
    public int CallCount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class VocabularyPracticeSession
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid BookId { get; set; }
    public Book Book { get; set; } = null!;
    public Guid? ScopeStartParagraphId { get; set; }
    public Guid? ScopeEndParagraphId { get; set; }
    public string ScopeTitle { get; set; } = "Whole book";
    public VocabularyPracticeStatus Status { get; set; } = VocabularyPracticeStatus.Recognition;
    public VocabularyPracticeSessionMode Mode { get; set; } = VocabularyPracticeSessionMode.Legacy;
    public QuizGenerationStatus QuizGenerationStatus { get; set; } = QuizGenerationStatus.NotRequired;
    public Guid? QuizGenerationAttemptId { get; set; }
    public string? QuizGenerationFailureCode { get; set; }
    public string? QuizGenerationFailureMessage { get; set; }
    public int RequestedCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? WrittenStartedAt { get; set; }
    public WrittenBatchStatus WrittenBatchStatus { get; set; } = WrittenBatchStatus.NotStarted;
    public Guid? WrittenBatchAttemptId { get; set; }
    public string? WrittenBatchInputHash { get; set; }
    public DateTimeOffset? WrittenBatchLeaseExpiresAt { get; set; }
    public string? WrittenBatchFailureCode { get; set; }
    public string? WrittenBatchFailureMessage { get; set; }
    public List<VocabularyPracticeItem> Items { get; set; } = [];
}

public sealed class VocabularyPracticeItem
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public VocabularyPracticeSession Session { get; set; } = null!;
    public Guid SourceNoteId { get; set; }
    public Guid SourceParagraphId { get; set; }
    public int Order { get; set; }
    public string SelectedText { get; set; } = "";
    public string NormalizedSelection { get; set; } = "";
    public string ContextualMeaning { get; set; } = "";
    public string SourceSentence { get; set; } = "";
    public int SourcePage { get; set; }
    public string QuestionSentence { get; set; } = "";
    public VocabularyQuestionMode Mode { get; set; }
    public string ChoicesJson { get; set; } = "[]";
    public string? SubmittedAnswer { get; set; }
    public bool? RecognitionCorrect { get; set; }
    public bool RecognitionSkipped { get; set; }
    public DateTimeOffset? RecognitionAnsweredAt { get; set; }
    public int? WrittenOrder { get; set; }
    public bool WrittenSkipped { get; set; }
    public DateTimeOffset? WrittenSkippedAt { get; set; }
    public Guid? ActiveWrittenAttemptId { get; set; }
    public List<VocabularyWrittenAttempt> WrittenAttempts { get; set; } = [];
}

public sealed class VocabularyWrittenAttempt
{
    public Guid Id { get; set; }
    public Guid PracticeItemId { get; set; }
    public VocabularyPracticeItem PracticeItem { get; set; } = null!;
    public int Revision { get; set; }
    public WrittenAssessmentStatus Status { get; set; } = WrittenAssessmentStatus.Pending;
    public string MeaningAnswer { get; set; } = "";
    public string SentenceAnswer { get; set; } = "";
    public bool? MeaningUnderstood { get; set; }
    public string? MeaningFeedback { get; set; }
    public bool? UsageCorrect { get; set; }
    public string? UsageFeedback { get; set; }
    public bool? GrammarCorrect { get; set; }
    public string? GrammarFeedback { get; set; }
    public string? SuggestedCorrection { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureMessage { get; set; }
    public string? ProviderLabel { get; set; }
    public string? Model { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

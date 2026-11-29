using Margin.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Margin.Api.Data;

public sealed class MarginDbContext(DbContextOptions<MarginDbContext> options) : DbContext(options)
{
    public DbSet<Book> Books => Set<Book>();
    public DbSet<Paragraph> Paragraphs => Set<Paragraph>();
    public DbSet<Chapter> Chapters => Set<Chapter>();
    public DbSet<ReadingPosition> ReadingPositions => Set<ReadingPosition>();
    public DbSet<VocabularyNote> VocabularyNotes => Set<VocabularyNote>();
    public DbSet<VocabularyPracticeSession> VocabularyPracticeSessions => Set<VocabularyPracticeSession>();
    public DbSet<VocabularyPracticeItem> VocabularyPracticeItems => Set<VocabularyPracticeItem>();
    public DbSet<VocabularyWrittenAttempt> VocabularyWrittenAttempts => Set<VocabularyWrittenAttempt>();
    public DbSet<ChapterReview> ChapterReviews => Set<ChapterReview>();
    public DbSet<ChapterReviewQuestion> ChapterReviewQuestions => Set<ChapterReviewQuestion>();
    public DbSet<ChapterReviewAnswer> ChapterReviewAnswers => Set<ChapterReviewAnswer>();
    public DbSet<ChapterReviewSummaryAttempt> ChapterReviewSummaryAttempts => Set<ChapterReviewSummaryAttempt>();
    public DbSet<AiDailyCallUsage> AiDailyCallUsages => Set<AiDailyCallUsage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AiDailyCallUsage>(entity =>
        {
            entity.HasKey(x => x.DateUtc);
            entity.Property(x => x.CallCount).IsConcurrencyToken();
        });

        modelBuilder.Entity<Book>(entity =>
        {
            entity.Property(x => x.Title).HasMaxLength(300);
            entity.Property(x => x.OriginalFileName).HasMaxLength(500);
            entity.Property(x => x.StorageKey).HasMaxLength(500);
            entity.Property(x => x.ProcessingStatus).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.ContentsOrigin).HasConversion<string>().HasMaxLength(32);
            entity.HasIndex(x => new { x.OwnerId, x.CreatedAt });
        });

        modelBuilder.Entity<Paragraph>(entity =>
        {
            entity.HasIndex(x => new { x.BookId, x.ReadingOrder }).IsUnique();
            entity.HasOne(x => x.Book).WithMany(x => x.Paragraphs).HasForeignKey(x => x.BookId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Chapter>(entity =>
        {
            entity.Property(x => x.Title).HasMaxLength(300);
            entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.ParentSectionTitle).HasMaxLength(300);
            entity.HasIndex(x => new { x.BookId, x.Order }).IsUnique();
            entity.HasOne(x => x.Book).WithMany(x => x.Chapters).HasForeignKey(x => x.BookId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReadingPosition>(entity =>
        {
            entity.HasKey(x => new { x.BookId, x.OwnerId });
            entity.HasOne<Book>().WithMany().HasForeignKey(x => x.BookId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VocabularyNote>(entity =>
        {
            entity.Property(x => x.SelectedText).HasMaxLength(320);
            entity.Property(x => x.NormalizedSelection).HasMaxLength(320);
            entity.Property(x => x.SourceSentence).HasMaxLength(4000);
            entity.Property(x => x.SourceContextHash).HasMaxLength(64);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.AttemptId).IsConcurrencyToken();
            entity.Property(x => x.ContextualMeaning).HasMaxLength(1200);
            entity.Property(x => x.PlainEnglishExplanation).HasMaxLength(2400);
            entity.Property(x => x.ExampleOne).HasMaxLength(1200);
            entity.Property(x => x.ExampleTwo).HasMaxLength(1200);
            entity.Property(x => x.FailureCode).HasMaxLength(64);
            entity.Property(x => x.FailureMessage).HasMaxLength(500);
            entity.Property(x => x.ProviderLabel).HasMaxLength(100);
            entity.Property(x => x.Model).HasMaxLength(200);
            entity.HasIndex(x => new { x.OwnerId, x.BookId, x.ParagraphId, x.StartOffset, x.EndOffset, x.SourceContextHash })
                .IsUnique().HasDatabaseName("UX_VocabularyNotes_Occurrence");
            entity.HasIndex(x => new { x.OwnerId, x.BookId, x.Status }).HasDatabaseName("IX_VocabularyNotes_BookStatus");
            entity.HasOne(x => x.Book).WithMany().HasForeignKey(x => x.BookId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VocabularyPracticeSession>(entity =>
        {
            entity.Property(x => x.ScopeTitle).HasMaxLength(300);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.Mode).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.QuizGenerationStatus).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.QuizGenerationFailureCode).HasMaxLength(64);
            entity.Property(x => x.QuizGenerationFailureMessage).HasMaxLength(500);
            entity.Property(x => x.WrittenBatchStatus).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.WrittenBatchInputHash).HasMaxLength(64);
            entity.Property(x => x.WrittenBatchFailureCode).HasMaxLength(64);
            entity.Property(x => x.WrittenBatchFailureMessage).HasMaxLength(500);
            entity.HasIndex(x => new { x.OwnerId, x.BookId, x.Status });
            entity.HasOne(x => x.Book).WithMany().HasForeignKey(x => x.BookId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VocabularyPracticeItem>(entity =>
        {
            entity.Property(x => x.SelectedText).HasMaxLength(320);
            entity.Property(x => x.NormalizedSelection).HasMaxLength(320);
            entity.Property(x => x.ContextualMeaning).HasMaxLength(1200);
            entity.Property(x => x.SourceSentence).HasMaxLength(4000);
            entity.Property(x => x.QuestionSentence).HasMaxLength(2000);
            entity.Property(x => x.ChoicesJson).HasMaxLength(2000);
            entity.Property(x => x.SubmittedAnswer).HasMaxLength(320);
            entity.Property(x => x.Mode).HasConversion<string>().HasMaxLength(32);
            entity.HasIndex(x => new { x.SessionId, x.Order }).IsUnique();
            entity.HasOne(x => x.Session).WithMany(x => x.Items).HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VocabularyWrittenAttempt>(entity =>
        {
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.MeaningAnswer).HasMaxLength(2000);
            entity.Property(x => x.SentenceAnswer).HasMaxLength(2000);
            entity.Property(x => x.MeaningFeedback).HasMaxLength(1000);
            entity.Property(x => x.UsageFeedback).HasMaxLength(1000);
            entity.Property(x => x.GrammarFeedback).HasMaxLength(1000);
            entity.Property(x => x.SuggestedCorrection).HasMaxLength(2000);
            entity.Property(x => x.FailureCode).HasMaxLength(64);
            entity.Property(x => x.FailureMessage).HasMaxLength(500);
            entity.Property(x => x.ProviderLabel).HasMaxLength(100);
            entity.Property(x => x.Model).HasMaxLength(200);
            entity.HasIndex(x => new { x.PracticeItemId, x.Revision }).IsUnique();
            entity.HasOne(x => x.PracticeItem).WithMany(x => x.WrittenAttempts).HasForeignKey(x => x.PracticeItemId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ChapterReview>(entity =>
        {
            entity.Property(x => x.ContentFingerprint).HasMaxLength(64);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.ProgressionGranted);
            entity.Property(x => x.GenerationStatus).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.GenerationFailureCode).HasMaxLength(64);
            entity.Property(x => x.GenerationFailure).HasMaxLength(500);
            entity.Property(x => x.SummaryPrompt).HasMaxLength(1000);
            entity.Property(x => x.SummaryGuide).HasMaxLength(4000);
            entity.Property(x => x.SummaryDraft).HasMaxLength(6000);
            entity.Property(x => x.SummaryAssessmentInputHash).HasMaxLength(64);
            entity.Property(x => x.LastSummaryAssessedInputHash).HasMaxLength(64);
            entity.Property(x => x.BatchAssessmentInputHash).HasMaxLength(64);
            entity.Property(x => x.BatchAssessmentFailureCode).HasMaxLength(64);
            entity.Property(x => x.BatchAssessmentFailureMessage).HasMaxLength(500);
            entity.Property(x => x.SectionTitle).HasMaxLength(300);
            entity.HasIndex(x => new { x.OwnerId, x.BookId, x.ContentFingerprint }).IsUnique();
            entity.HasOne(x => x.Book).WithMany().HasForeignKey(x => x.BookId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ChapterReviewQuestion>(entity =>
        {
            entity.Property(x => x.Prompt).HasMaxLength(1000);
            entity.Property(x => x.AnswerGuide).HasMaxLength(4000);
            entity.Property(x => x.SourceParagraphIdsJson).HasMaxLength(3000);
            entity.Property(x => x.DraftAnswer).HasMaxLength(6000);
            entity.Property(x => x.AssessmentInputHash).HasMaxLength(64);
            entity.Property(x => x.LastAssessedInputHash).HasMaxLength(64);
            entity.HasIndex(x => new { x.ReviewId, x.Order }).IsUnique();
            entity.HasOne(x => x.Review).WithMany(x => x.Questions).HasForeignKey(x => x.ReviewId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ChapterReviewAnswer>(entity =>
        {
            entity.Property(x => x.Response).HasMaxLength(6000);
            entity.Property(x => x.UnderstandingStatus).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.UnderstandingFeedback).HasMaxLength(1500);
            entity.Property(x => x.GrammarFeedback).HasMaxLength(1500);
            entity.Property(x => x.WritingCorrectionsJson).HasMaxLength(4000);
            entity.Property(x => x.SourceParagraphIdsJson).HasMaxLength(3000);
            entity.Property(x => x.ExplanationInputHash).HasMaxLength(64);
            entity.Property(x => x.FeedbackExplanation).HasMaxLength(3000);
            entity.Property(x => x.FeedbackExplanationVersionHash).HasMaxLength(64);
            entity.HasIndex(x => new { x.QuestionId, x.Revision }).IsUnique();
            entity.HasOne(x => x.Question).WithMany(x => x.Answers).HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ChapterReviewSummaryAttempt>(entity =>
        {
            entity.Property(x => x.Response).HasMaxLength(6000);
            entity.Property(x => x.UnderstandingStatus).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.UnderstandingFeedback).HasMaxLength(1500);
            entity.Property(x => x.GrammarFeedback).HasMaxLength(1500);
            entity.Property(x => x.WritingCorrectionsJson).HasMaxLength(4000);
            entity.Property(x => x.SourceParagraphIdsJson).HasMaxLength(3000);
            entity.Property(x => x.ExplanationInputHash).HasMaxLength(64);
            entity.Property(x => x.FeedbackExplanation).HasMaxLength(3000);
            entity.Property(x => x.FeedbackExplanationVersionHash).HasMaxLength(64);
            entity.HasIndex(x => new { x.ReviewId, x.Revision }).IsUnique();
            entity.HasOne(x => x.Review).WithMany(x => x.SummaryAttempts).HasForeignKey(x => x.ReviewId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

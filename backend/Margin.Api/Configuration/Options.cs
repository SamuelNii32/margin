namespace Margin.Api.Configuration;

public sealed class DocumentStorageOptions
{
    public const string Section = "DocumentStorage";
    public string Provider { get; set; } = "Local";
    public string LocalRoot { get; set; } = "App_Data/documents";
}

public sealed class PdfProcessingOptions
{
    public const string Section = "PdfProcessing";
    public long MaxFileBytes { get; set; } = 50 * 1024 * 1024;
    public int MaxPages { get; set; } = 800;
    public int MinimumLettersPerUsablePage { get; set; } = 40;
    public double MaximumLowTextPageRatio { get; set; } = 0.7;
}

public sealed class DevelopmentIdentityOptions
{
    public const string Section = "DevelopmentIdentity";
    public bool Enabled { get; set; }
    public Guid UserId { get; set; }
}

public sealed class SupabaseAuthOptions
{
    public const string Section = "SupabaseAuth";
    public string? Issuer { get; set; }
    public string? Audience { get; set; } = "authenticated";
    public string? JwtSecret { get; set; }
    public string? OpenIdConfigurationUrl { get; set; }
    public Guid AllowedUserId { get; set; }
    public Guid[] AllowedUserIds { get; set; } = [];

    public bool HasAllowedUsers => AllowedUserId != Guid.Empty || AllowedUserIds.Any(id => id != Guid.Empty);
    public bool IsAllowedUser(Guid userId) => userId != Guid.Empty
        && (userId == AllowedUserId || AllowedUserIds.Contains(userId));
}

public sealed class SupabaseStorageOptions
{
    public const string Section = "SupabaseStorage";
    public string? Url { get; set; }
    public string? Bucket { get; set; }
    public string? ServiceRoleKey { get; set; }
}

public sealed class AiOptions
{
    public const string Section = "Ai";
    public string? ChatCompletionsEndpoint { get; set; }
    public string? ApiKey { get; set; }
    public string? Model { get; set; }
    public string ProviderLabel { get; set; } = "openai-compatible";
    public string? ReasoningEffort { get; set; }
    public int TimeoutSeconds { get; set; } = 25;
    public int ChapterReviewGenerationTimeoutSeconds { get; set; } = 120;
    public int MaxOutputTokens { get; set; } = 450;
    public int ChapterReviewGenerationMaxOutputTokens { get; set; } = 4_000;
    public int ChapterReviewAssessmentBatchMaxOutputTokens { get; set; } = 6_000;
    public string? ChapterReviewAssessmentBatchReasoningEffort { get; set; }
    public int ChapterReviewAssessmentBatchTimeoutSeconds { get; set; } = 120;
    public int ChapterReviewFeedbackExplanationMaxOutputTokens { get; set; } = 900;
    public int ChapterReviewFeedbackExplanationTimeoutSeconds { get; set; } = 60;
    public int ReservationMinutes { get; set; } = 3;
    public int SaveRecoveryMinutes { get; set; } = 15;
    public int MaxInputCharacters { get; set; } = 150_000;
    public int DailyCallLimit { get; set; } = 100;
}

public sealed class TestingOptions
{
    public const string Section = "Testing";
    public bool Enabled { get; set; }
    public bool UseDeterministicAi { get; set; }
    public Guid UserId { get; set; }
}

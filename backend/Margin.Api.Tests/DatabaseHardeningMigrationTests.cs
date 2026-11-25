using System.Text.RegularExpressions;
using Margin.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Margin.Api.Tests;

public sealed class DatabaseHardeningMigrationTests
{
    private static readonly string[] AuditedTables =
    [
        "AiDailyCallUsages", "Books", "Chapters", "ChapterReviews", "ChapterReviewAnswers",
        "ChapterReviewQuestions", "ChapterReviewSummaryAttempts", "Paragraphs", "ReadingPositions",
        "VocabularyNotes", "VocabularyPracticeItems", "VocabularyPracticeSessions",
        "VocabularyWrittenAttempts", "__EFMigrationsHistory"
    ];

    [Fact]
    public void Hardening_migration_denies_data_api_roles_and_enables_rls_without_permissive_policies()
    {
        var options = new DbContextOptionsBuilder<MarginDbContext>()
            .UseNpgsql("Host=localhost;Database=margin_sql_generation;Username=postgres;Password=not-used")
            .Options;
        using var db = new MarginDbContext(options);
        var migrator = db.GetService<IMigrator>();

        var sql = migrator.GenerateScript(
            "20261117185003_AddChapterReviewFailureRecovery",
            "20261124120000_HardenPublicDataAccess",
            MigrationsSqlGenerationOptions.NoTransactions);

        foreach (var table in AuditedTables)
        {
            Assert.Contains($"REVOKE ALL PRIVILEGES ON TABLE public.\"{table}\" FROM PUBLIC, anon, authenticated, service_role;", sql, StringComparison.Ordinal);
            Assert.Contains($"ALTER TABLE public.\"{table}\" ENABLE ROW LEVEL SECURITY;", sql, StringComparison.Ordinal);
        }

        Assert.Equal(AuditedTables.Length, Regex.Matches(sql, "ENABLE ROW LEVEL SECURITY", RegexOptions.CultureInvariant).Count);
        Assert.Contains("ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public REVOKE ALL PRIVILEGES ON TABLES", sql, StringComparison.Ordinal);
        Assert.Contains("ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public REVOKE ALL PRIVILEGES ON SEQUENCES", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER DEFAULT PRIVILEGES FOR ROLE postgres REVOKE", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ON FUNCTIONS", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE POLICY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("FORCE ROW LEVEL SECURITY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("GRANT ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("auth.", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("storage.", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("realtime.", sql, StringComparison.OrdinalIgnoreCase);
    }
}

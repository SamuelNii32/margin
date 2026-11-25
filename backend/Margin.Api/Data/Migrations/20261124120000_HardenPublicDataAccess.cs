using Margin.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

[DbContext(typeof(MarginDbContext))]
[Migration("20261124120000_HardenPublicDataAccess")]
public partial class HardenPublicDataAccess : Migration
{
    private static readonly string[] MarginTables =
    [
        "AiDailyCallUsages",
        "Books",
        "Chapters",
        "ChapterReviews",
        "ChapterReviewAnswers",
        "ChapterReviewQuestions",
        "ChapterReviewSummaryAttempts",
        "Paragraphs",
        "ReadingPositions",
        "VocabularyNotes",
        "VocabularyPracticeItems",
        "VocabularyPracticeSessions",
        "VocabularyWrittenAttempts",
        "__EFMigrationsHistory"
    ];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var table in MarginTables)
        {
            migrationBuilder.Sql($"REVOKE ALL PRIVILEGES ON TABLE public.\"{table}\" FROM PUBLIC, anon, authenticated, service_role;");
            migrationBuilder.Sql($"ALTER TABLE public.\"{table}\" ENABLE ROW LEVEL SECURITY;");
        }

        migrationBuilder.Sql("ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public REVOKE ALL PRIVILEGES ON TABLES FROM PUBLIC, anon, authenticated, service_role;");
        migrationBuilder.Sql("ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public REVOKE ALL PRIVILEGES ON SEQUENCES FROM PUBLIC, anon, authenticated, service_role;");

        // PostgreSQL's PUBLIC EXECUTE default for functions is global. A schema-scoped
        // REVOKE cannot subtract it, while a global REVOKE here would also affect future
        // Supabase-managed functions. Margin migrations that add a public function must
        // therefore revoke its privileges explicitly in that same migration.
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in MarginTables)
            migrationBuilder.Sql($"ALTER TABLE public.\"{table}\" DISABLE ROW LEVEL SECURITY;");

        // Deliberately do not restore browser-role grants or permissive default privileges.
        // Rolling application code back must not silently re-expose Margin data through the Data API.
    }
}

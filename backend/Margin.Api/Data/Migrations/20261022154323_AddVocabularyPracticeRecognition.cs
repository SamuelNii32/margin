using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

[DbContext(typeof(MarginDbContext))]
[Migration("20261022154323_AddVocabularyPracticeRecognition")]
public partial class AddVocabularyPracticeRecognition : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "VocabularyPracticeSessions", columns: table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false), OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
            BookId = table.Column<Guid>(type: "uuid", nullable: false), ScopeStartParagraphId = table.Column<Guid>(type: "uuid", nullable: true),
            ScopeEndParagraphId = table.Column<Guid>(type: "uuid", nullable: true), ScopeTitle = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
            Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false), RequestedCount = table.Column<int>(type: "integer", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false), UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_VocabularyPracticeSessions", x => x.Id);
            table.ForeignKey("FK_VocabularyPracticeSessions_Books_BookId", x => x.BookId, "Books", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateTable(name: "VocabularyPracticeItems", columns: table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false), SessionId = table.Column<Guid>(type: "uuid", nullable: false),
            SourceNoteId = table.Column<Guid>(type: "uuid", nullable: false), SourceParagraphId = table.Column<Guid>(type: "uuid", nullable: false),
            Order = table.Column<int>(type: "integer", nullable: false), SelectedText = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
            NormalizedSelection = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false), ContextualMeaning = table.Column<string>(type: "character varying(1200)", maxLength: 1200, nullable: false),
            SourceSentence = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false), SourcePage = table.Column<int>(type: "integer", nullable: false),
            QuestionSentence = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false), Mode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
            ChoicesJson = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false), SubmittedAnswer = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
            RecognitionCorrect = table.Column<bool>(type: "boolean", nullable: true), RecognitionSkipped = table.Column<bool>(type: "boolean", nullable: false),
            RecognitionAnsweredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_VocabularyPracticeItems", x => x.Id);
            table.ForeignKey("FK_VocabularyPracticeItems_VocabularyPracticeSessions_SessionId", x => x.SessionId, "VocabularyPracticeSessions", "Id", onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_VocabularyPracticeItems_SessionId_Order", "VocabularyPracticeItems", new[] { "SessionId", "Order" }, unique: true);
        migrationBuilder.CreateIndex("IX_VocabularyPracticeSessions_BookId", "VocabularyPracticeSessions", "BookId");
        migrationBuilder.CreateIndex("IX_VocabularyPracticeSessions_OwnerId_BookId_Status", "VocabularyPracticeSessions", new[] { "OwnerId", "BookId", "Status" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("VocabularyPracticeItems");
        migrationBuilder.DropTable("VocabularyPracticeSessions");
    }
}

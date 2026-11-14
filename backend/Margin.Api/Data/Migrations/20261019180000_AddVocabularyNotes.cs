using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

[DbContext(typeof(MarginDbContext))]
[Migration("20261019180000_AddVocabularyNotes")]
public partial class AddVocabularyNotes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "VocabularyNotes",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                BookId = table.Column<Guid>(type: "uuid", nullable: false),
                ParagraphId = table.Column<Guid>(type: "uuid", nullable: false),
                StartOffset = table.Column<int>(type: "integer", nullable: false),
                EndOffset = table.Column<int>(type: "integer", nullable: false),
                SelectedText = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                NormalizedSelection = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                SourceSentence = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                SourceContextHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                SourcePage = table.Column<int>(type: "integer", nullable: false),
                Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                AttemptId = table.Column<Guid>(type: "uuid", nullable: false),
                LeaseExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ContextualMeaning = table.Column<string>(type: "character varying(1200)", maxLength: 1200, nullable: true),
                PlainEnglishExplanation = table.Column<string>(type: "character varying(2400)", maxLength: 2400, nullable: true),
                ExampleOne = table.Column<string>(type: "character varying(1200)", maxLength: 1200, nullable: true),
                ExampleTwo = table.Column<string>(type: "character varying(1200)", maxLength: 1200, nullable: true),
                FailureCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                FailureMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                ProviderLabel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                AttemptCount = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_VocabularyNotes", x => x.Id);
                table.ForeignKey("FK_VocabularyNotes_Books_BookId", x => x.BookId, "Books", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex("IX_VocabularyNotes_BookStatus", "VocabularyNotes", new[] { "OwnerId", "BookId", "Status" });
        migrationBuilder.CreateIndex("IX_VocabularyNotes_BookId", "VocabularyNotes", "BookId");
        migrationBuilder.CreateIndex("UX_VocabularyNotes_Occurrence", "VocabularyNotes",
            new[] { "OwnerId", "BookId", "ParagraphId", "StartOffset", "EndOffset", "SourceContextHash" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("VocabularyNotes");
}

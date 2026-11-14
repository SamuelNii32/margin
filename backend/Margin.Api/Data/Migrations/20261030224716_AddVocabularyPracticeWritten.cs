using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVocabularyPracticeWritten : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WrittenStartedAt",
                table: "VocabularyPracticeSessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ActiveWrittenAttemptId",
                table: "VocabularyPracticeItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WrittenOrder",
                table: "VocabularyPracticeItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WrittenSkipped",
                table: "VocabularyPracticeItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WrittenSkippedAt",
                table: "VocabularyPracticeItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "VocabularyWrittenAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    MeaningAnswer = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    SentenceAnswer = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    MeaningUnderstood = table.Column<bool>(type: "boolean", nullable: true),
                    MeaningFeedback = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    UsageCorrect = table.Column<bool>(type: "boolean", nullable: true),
                    UsageFeedback = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    GrammarCorrect = table.Column<bool>(type: "boolean", nullable: true),
                    GrammarFeedback = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    SuggestedCorrection = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    FailureMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ProviderLabel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VocabularyWrittenAttempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VocabularyWrittenAttempts_VocabularyPracticeItems_PracticeI~",
                        column: x => x.PracticeItemId,
                        principalTable: "VocabularyPracticeItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VocabularyWrittenAttempts_PracticeItemId_Revision",
                table: "VocabularyWrittenAttempts",
                columns: new[] { "PracticeItemId", "Revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VocabularyWrittenAttempts");

            migrationBuilder.DropColumn(
                name: "WrittenStartedAt",
                table: "VocabularyPracticeSessions");

            migrationBuilder.DropColumn(
                name: "ActiveWrittenAttemptId",
                table: "VocabularyPracticeItems");

            migrationBuilder.DropColumn(
                name: "WrittenOrder",
                table: "VocabularyPracticeItems");

            migrationBuilder.DropColumn(
                name: "WrittenSkipped",
                table: "VocabularyPracticeItems");

            migrationBuilder.DropColumn(
                name: "WrittenSkippedAt",
                table: "VocabularyPracticeItems");
        }
    }
}

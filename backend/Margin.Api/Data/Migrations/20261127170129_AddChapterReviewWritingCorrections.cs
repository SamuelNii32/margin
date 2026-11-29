using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddChapterReviewWritingCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WritingCorrectionsJson",
                table: "ChapterReviewSummaryAttempts",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WritingCorrectionsJson",
                table: "ChapterReviewAnswers",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WritingCorrectionsJson",
                table: "ChapterReviewSummaryAttempts");

            migrationBuilder.DropColumn(
                name: "WritingCorrectionsJson",
                table: "ChapterReviewAnswers");
        }
    }
}

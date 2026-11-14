using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class HardenChapterReviewAssessmentReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastSummaryAssessedInputHash",
                table: "ChapterReviews",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SummaryAssessmentAttemptId",
                table: "ChapterReviews",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SummaryAssessmentInputHash",
                table: "ChapterReviews",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SummaryAssessmentLeaseExpiresAt",
                table: "ChapterReviews",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssessmentAttemptId",
                table: "ChapterReviewQuestions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssessmentInputHash",
                table: "ChapterReviewQuestions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AssessmentLeaseExpiresAt",
                table: "ChapterReviewQuestions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastAssessedInputHash",
                table: "ChapterReviewQuestions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastSummaryAssessedInputHash",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "SummaryAssessmentAttemptId",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "SummaryAssessmentInputHash",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "SummaryAssessmentLeaseExpiresAt",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "AssessmentAttemptId",
                table: "ChapterReviewQuestions");

            migrationBuilder.DropColumn(
                name: "AssessmentInputHash",
                table: "ChapterReviewQuestions");

            migrationBuilder.DropColumn(
                name: "AssessmentLeaseExpiresAt",
                table: "ChapterReviewQuestions");

            migrationBuilder.DropColumn(
                name: "LastAssessedInputHash",
                table: "ChapterReviewQuestions");
        }
    }
}

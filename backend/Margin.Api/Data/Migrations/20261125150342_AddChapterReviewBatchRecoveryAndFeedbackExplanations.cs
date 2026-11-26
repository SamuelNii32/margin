using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddChapterReviewBatchRecoveryAndFeedbackExplanations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ExplanationAttemptId",
                table: "ChapterReviewSummaryAttempts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExplanationInputHash",
                table: "ChapterReviewSummaryAttempts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExplanationLeaseExpiresAt",
                table: "ChapterReviewSummaryAttempts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FeedbackExplanation",
                table: "ChapterReviewSummaryAttempts",
                type: "character varying(3000)",
                maxLength: 3000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FeedbackExplanationVersionHash",
                table: "ChapterReviewSummaryAttempts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BatchAssessmentAttemptId",
                table: "ChapterReviews",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BatchAssessmentFailureCode",
                table: "ChapterReviews",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BatchAssessmentFailureMessage",
                table: "ChapterReviews",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BatchAssessmentInputHash",
                table: "ChapterReviews",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BatchAssessmentLeaseExpiresAt",
                table: "ChapterReviews",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BatchAssessmentRecoveryToken",
                table: "ChapterReviews",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExplanationAttemptId",
                table: "ChapterReviewAnswers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExplanationInputHash",
                table: "ChapterReviewAnswers",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExplanationLeaseExpiresAt",
                table: "ChapterReviewAnswers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FeedbackExplanation",
                table: "ChapterReviewAnswers",
                type: "character varying(3000)",
                maxLength: 3000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FeedbackExplanationVersionHash",
                table: "ChapterReviewAnswers",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExplanationAttemptId",
                table: "ChapterReviewSummaryAttempts");

            migrationBuilder.DropColumn(
                name: "ExplanationInputHash",
                table: "ChapterReviewSummaryAttempts");

            migrationBuilder.DropColumn(
                name: "ExplanationLeaseExpiresAt",
                table: "ChapterReviewSummaryAttempts");

            migrationBuilder.DropColumn(
                name: "FeedbackExplanation",
                table: "ChapterReviewSummaryAttempts");

            migrationBuilder.DropColumn(
                name: "FeedbackExplanationVersionHash",
                table: "ChapterReviewSummaryAttempts");

            migrationBuilder.DropColumn(
                name: "BatchAssessmentAttemptId",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "BatchAssessmentFailureCode",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "BatchAssessmentFailureMessage",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "BatchAssessmentInputHash",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "BatchAssessmentLeaseExpiresAt",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "BatchAssessmentRecoveryToken",
                table: "ChapterReviews");

            migrationBuilder.DropColumn(
                name: "ExplanationAttemptId",
                table: "ChapterReviewAnswers");

            migrationBuilder.DropColumn(
                name: "ExplanationInputHash",
                table: "ChapterReviewAnswers");

            migrationBuilder.DropColumn(
                name: "ExplanationLeaseExpiresAt",
                table: "ChapterReviewAnswers");

            migrationBuilder.DropColumn(
                name: "FeedbackExplanation",
                table: "ChapterReviewAnswers");

            migrationBuilder.DropColumn(
                name: "FeedbackExplanationVersionHash",
                table: "ChapterReviewAnswers");
        }
    }
}

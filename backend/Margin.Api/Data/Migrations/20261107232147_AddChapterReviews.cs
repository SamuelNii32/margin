using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddChapterReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ChapterReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    BookId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChapterSnapshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartParagraphId = table.Column<Guid>(type: "uuid", nullable: false),
                    EndParagraphId = table.Column<Guid>(type: "uuid", nullable: false),
                    SectionTitle = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    StartReadingOrder = table.Column<int>(type: "integer", nullable: false),
                    EndReadingOrder = table.Column<int>(type: "integer", nullable: false),
                    ContentFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    GenerationStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    GenerationAttemptId = table.Column<Guid>(type: "uuid", nullable: true),
                    GenerationFailure = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SummaryPrompt = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    SummaryGuide = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    SummaryDraft = table.Column<string>(type: "character varying(6000)", maxLength: 6000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChapterReviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChapterReviews_Books_BookId",
                        column: x => x.BookId,
                        principalTable: "Books",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChapterReviewQuestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewId = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    Prompt = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    AnswerGuide = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    SourceParagraphIdsJson = table.Column<string>(type: "character varying(3000)", maxLength: 3000, nullable: false),
                    DraftAnswer = table.Column<string>(type: "character varying(6000)", maxLength: 6000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChapterReviewQuestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChapterReviewQuestions_ChapterReviews_ReviewId",
                        column: x => x.ReviewId,
                        principalTable: "ChapterReviews",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChapterReviewSummaryAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Response = table.Column<string>(type: "character varying(6000)", maxLength: 6000, nullable: false),
                    UnderstandingStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    UnderstandingFeedback = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: false),
                    GrammarFeedback = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: false),
                    SourceParagraphIdsJson = table.Column<string>(type: "character varying(3000)", maxLength: 3000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChapterReviewSummaryAttempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChapterReviewSummaryAttempts_ChapterReviews_ReviewId",
                        column: x => x.ReviewId,
                        principalTable: "ChapterReviews",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChapterReviewAnswers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    QuestionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Response = table.Column<string>(type: "character varying(6000)", maxLength: 6000, nullable: false),
                    UnderstandingStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    UnderstandingFeedback = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: false),
                    GrammarFeedback = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: false),
                    SourceParagraphIdsJson = table.Column<string>(type: "character varying(3000)", maxLength: 3000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChapterReviewAnswers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChapterReviewAnswers_ChapterReviewQuestions_QuestionId",
                        column: x => x.QuestionId,
                        principalTable: "ChapterReviewQuestions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChapterReviewAnswers_QuestionId_Revision",
                table: "ChapterReviewAnswers",
                columns: new[] { "QuestionId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChapterReviewQuestions_ReviewId_Order",
                table: "ChapterReviewQuestions",
                columns: new[] { "ReviewId", "Order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChapterReviews_BookId",
                table: "ChapterReviews",
                column: "BookId");

            migrationBuilder.CreateIndex(
                name: "IX_ChapterReviews_OwnerId_BookId_ContentFingerprint",
                table: "ChapterReviews",
                columns: new[] { "OwnerId", "BookId", "ContentFingerprint" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChapterReviewSummaryAttempts_ReviewId_Revision",
                table: "ChapterReviewSummaryAttempts",
                columns: new[] { "ReviewId", "Revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChapterReviewAnswers");

            migrationBuilder.DropTable(
                name: "ChapterReviewSummaryAttempts");

            migrationBuilder.DropTable(
                name: "ChapterReviewQuestions");

            migrationBuilder.DropTable(
                name: "ChapterReviews");
        }
    }
}

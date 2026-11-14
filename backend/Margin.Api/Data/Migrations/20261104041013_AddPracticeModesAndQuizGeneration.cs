using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPracticeModesAndQuizGeneration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Mode",
                table: "VocabularyPracticeSessions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Legacy");

            migrationBuilder.AddColumn<Guid>(
                name: "QuizGenerationAttemptId",
                table: "VocabularyPracticeSessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuizGenerationFailureCode",
                table: "VocabularyPracticeSessions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuizGenerationFailureMessage",
                table: "VocabularyPracticeSessions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QuizGenerationStatus",
                table: "VocabularyPracticeSessions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "NotRequired");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Mode",
                table: "VocabularyPracticeSessions");

            migrationBuilder.DropColumn(
                name: "QuizGenerationAttemptId",
                table: "VocabularyPracticeSessions");

            migrationBuilder.DropColumn(
                name: "QuizGenerationFailureCode",
                table: "VocabularyPracticeSessions");

            migrationBuilder.DropColumn(
                name: "QuizGenerationFailureMessage",
                table: "VocabularyPracticeSessions");

            migrationBuilder.DropColumn(
                name: "QuizGenerationStatus",
                table: "VocabularyPracticeSessions");
        }
    }
}

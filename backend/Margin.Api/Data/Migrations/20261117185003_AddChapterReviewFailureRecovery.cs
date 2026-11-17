using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

public partial class AddChapterReviewFailureRecovery : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "GenerationFailureCode",
            table: "ChapterReviews",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "GenerationRecoveryToken",
            table: "ChapterReviews",
            type: "text",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "GenerationFailureCode", table: "ChapterReviews");
        migrationBuilder.DropColumn(name: "GenerationRecoveryToken", table: "ChapterReviews");
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

public partial class GateNeedsRevisitProgression : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "ProgressionGranted",
            table: "ChapterReviews",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // Reviews written by earlier builds could only be marked NeedsRevisit
        // after the continue action, so preserve their existing unlock state.
        migrationBuilder.Sql("UPDATE \"ChapterReviews\" SET \"ProgressionGranted\" = TRUE WHERE \"Status\" = 'NeedsRevisit';");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ProgressionGranted", table: "ChapterReviews");
    }
}

using Margin.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

[DbContext(typeof(MarginDbContext))]
[Migration("20261016210000_AddReadingMapStructure")]
public partial class AddReadingMapStructure : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "HasCustomReadingMap", table: "Books", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<int>(
            name: "HierarchyLevel", table: "Chapters", type: "integer", nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<string>(
            name: "Kind", table: "Chapters", type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "Chapter");
        migrationBuilder.AddColumn<string>(
            name: "ParentSectionTitle", table: "Chapters", type: "character varying(300)", maxLength: 300, nullable: true);

        // Preserve reading maps explicitly saved before this structure was introduced.
        migrationBuilder.Sql("""
            UPDATE "Books" AS b
            SET "HasCustomReadingMap" = TRUE
            WHERE (SELECT COUNT(*) FROM "Chapters" AS c WHERE c."BookId" = b."Id") > 1
               OR EXISTS (SELECT 1 FROM "Chapters" AS c WHERE c."BookId" = b."Id" AND c."IsFrontMatter")
               OR EXISTS (SELECT 1 FROM "Chapters" AS c WHERE c."BookId" = b."Id" AND c."Title" <> 'Full book');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "HasCustomReadingMap", table: "Books");
        migrationBuilder.DropColumn(name: "HierarchyLevel", table: "Chapters");
        migrationBuilder.DropColumn(name: "Kind", table: "Chapters");
        migrationBuilder.DropColumn(name: "ParentSectionTitle", table: "Chapters");
    }
}

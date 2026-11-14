using Margin.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

[DbContext(typeof(MarginDbContext))]
[Migration("20261016211000_NormalizeLegacyReadingMapKinds")]
public partial class NormalizeLegacyReadingMapKinds : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "Chapters"
            SET "Kind" = 'FrontMatter'
            WHERE "IsFrontMatter" = TRUE;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE "Chapters"
            SET "Kind" = 'Chapter'
            WHERE "IsFrontMatter" = TRUE;
            """);
    }
}

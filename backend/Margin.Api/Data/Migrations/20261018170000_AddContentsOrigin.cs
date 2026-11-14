using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

[DbContext(typeof(MarginDbContext))]
[Migration("20261018170000_AddContentsOrigin")]
public partial class AddContentsOrigin : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ContentsOrigin",
            table: "Books",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "Unconfirmed");

        migrationBuilder.Sql("""
            UPDATE "Books"
            SET "ContentsOrigin" = 'Detected'
            WHERE "HasCustomReadingMap" = TRUE;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "ContentsOrigin", table: "Books");
}

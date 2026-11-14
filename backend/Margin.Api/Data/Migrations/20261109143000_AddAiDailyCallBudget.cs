using System;
using Margin.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

[DbContext(typeof(MarginDbContext))]
[Migration("20261109143000_AddAiDailyCallBudget")]
public partial class AddAiDailyCallBudget : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AiDailyCallUsages",
            columns: table => new
            {
                DateUtc = table.Column<DateOnly>(type: "date", nullable: false),
                CallCount = table.Column<int>(type: "integer", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_AiDailyCallUsages", x => x.DateUtc));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "AiDailyCallUsages");
}

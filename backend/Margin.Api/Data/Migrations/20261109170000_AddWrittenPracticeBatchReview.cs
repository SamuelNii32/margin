using System;
using Margin.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Margin.Api.Data.Migrations;

[DbContext(typeof(MarginDbContext))]
[Migration("20261109170000_AddWrittenPracticeBatchReview")]
public partial class AddWrittenPracticeBatchReview : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(name: "WrittenBatchAttemptId", table: "VocabularyPracticeSessions", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<string>(name: "WrittenBatchFailureCode", table: "VocabularyPracticeSessions", type: "character varying(64)", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>(name: "WrittenBatchFailureMessage", table: "VocabularyPracticeSessions", type: "character varying(500)", maxLength: 500, nullable: true);
        migrationBuilder.AddColumn<string>(name: "WrittenBatchInputHash", table: "VocabularyPracticeSessions", type: "character varying(64)", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>(name: "WrittenBatchLeaseExpiresAt", table: "VocabularyPracticeSessions", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<string>(name: "WrittenBatchStatus", table: "VocabularyPracticeSessions", type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "NotStarted");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "WrittenBatchAttemptId", table: "VocabularyPracticeSessions");
        migrationBuilder.DropColumn(name: "WrittenBatchFailureCode", table: "VocabularyPracticeSessions");
        migrationBuilder.DropColumn(name: "WrittenBatchFailureMessage", table: "VocabularyPracticeSessions");
        migrationBuilder.DropColumn(name: "WrittenBatchInputHash", table: "VocabularyPracticeSessions");
        migrationBuilder.DropColumn(name: "WrittenBatchLeaseExpiresAt", table: "VocabularyPracticeSessions");
        migrationBuilder.DropColumn(name: "WrittenBatchStatus", table: "VocabularyPracticeSessions");
    }
}

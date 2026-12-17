using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFileHealth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "file_health_issues",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CheckId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EntityKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    EntityId = table.Column<int>(type: "integer", nullable: false),
                    FileId = table.Column<int>(type: "integer", nullable: false),
                    Code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Path = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                    Detail = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    DataJson = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    ApplicableFixes = table.Column<string[]>(type: "text[]", nullable: false),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    ResolvedReason = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    FirstSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FirstSeenRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IgnoredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastFixId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LastFixStatus = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    LastFixError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    LastFixAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FixJobId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_file_health_issues", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "file_health_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerKey = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    JobId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    CheckIds = table.Column<string[]>(type: "text[]", nullable: false),
                    IncludePaths = table.Column<string[]>(type: "text[]", nullable: false),
                    OptionsJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_file_health_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "file_health_run_checks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    CheckId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Scanned = table.Column<int>(type: "integer", nullable: false),
                    NewCount = table.Column<int>(type: "integer", nullable: false),
                    StillPresentCount = table.Column<int>(type: "integer", nullable: false),
                    ResolvedCount = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_file_health_run_checks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_file_health_run_checks_file_health_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "file_health_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_file_health_issues_CheckId_EntityKind_EntityId_FileId_Code",
                table: "file_health_issues",
                columns: new[] { "CheckId", "EntityKind", "EntityId", "FileId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_file_health_issues_EntityKind_EntityId_Status",
                table: "file_health_issues",
                columns: new[] { "EntityKind", "EntityId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_file_health_issues_FileId",
                table: "file_health_issues",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_file_health_issues_LastSeenRunId",
                table: "file_health_issues",
                column: "LastSeenRunId");

            migrationBuilder.CreateIndex(
                name: "IX_file_health_issues_Status_CheckId",
                table: "file_health_issues",
                columns: new[] { "Status", "CheckId" });

            migrationBuilder.CreateIndex(
                name: "IX_file_health_run_checks_RunId_CheckId",
                table: "file_health_run_checks",
                columns: new[] { "RunId", "CheckId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_file_health_runs_ExpiresAt",
                table: "file_health_runs",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_file_health_runs_OwnerKey_CreatedAt",
                table: "file_health_runs",
                columns: new[] { "OwnerKey", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_file_health_runs_Status",
                table: "file_health_runs",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "file_health_issues");

            migrationBuilder.DropTable(
                name: "file_health_run_checks");

            migrationBuilder.DropTable(
                name: "file_health_runs");
        }
    }
}

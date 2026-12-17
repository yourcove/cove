using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFileHealthSubjectKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_file_health_issues_CheckId_EntityKind_EntityId_FileId_Code",
                table: "file_health_issues");

            migrationBuilder.AddColumn<string>(
                name: "SubjectKey",
                table: "file_health_issues",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            // Library-folder issues were keyed by a hashed entity id. Key them by their path as the app does (SHA-256 hex of the
            // stored, already normalized folder path, upper-cased where the host compares paths without case, as on Windows and
            // macOS) so ignored ones stay ignored.
            var keyedPath = Cove.Core.Common.FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase ? "upper(\"Path\")" : "\"Path\"";
            migrationBuilder.Sql($"""
                UPDATE file_health_issues
                SET "SubjectKey" = encode(sha256(convert_to({keyedPath}, 'UTF8')), 'hex'), "EntityId" = 0
                WHERE "EntityKind" = 'library-path' AND "Path" IS NOT NULL;
                DELETE FROM file_health_issues WHERE "EntityKind" = 'library-path' AND "Path" IS NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_file_health_issues_CheckId_EntityKind_EntityId_FileId_Code",
                table: "file_health_issues",
                columns: new[] { "CheckId", "EntityKind", "EntityId", "FileId", "Code" },
                unique: true,
                filter: "\"SubjectKey\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_file_health_issues_CheckId_EntityKind_SubjectKey",
                table: "file_health_issues",
                columns: new[] { "CheckId", "EntityKind", "SubjectKey" },
                unique: true,
                filter: "\"SubjectKey\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Path issues share entity and file id 0, which the restored index would reject, and the old schema cannot key them.
            migrationBuilder.Sql("DELETE FROM file_health_issues WHERE \"SubjectKey\" IS NOT NULL;");

            migrationBuilder.DropIndex(
                name: "IX_file_health_issues_CheckId_EntityKind_EntityId_FileId_Code",
                table: "file_health_issues");

            migrationBuilder.DropIndex(
                name: "IX_file_health_issues_CheckId_EntityKind_SubjectKey",
                table: "file_health_issues");

            migrationBuilder.DropColumn(
                name: "SubjectKey",
                table: "file_health_issues");

            migrationBuilder.CreateIndex(
                name: "IX_file_health_issues_CheckId_EntityKind_EntityId_FileId_Code",
                table: "file_health_issues",
                columns: new[] { "CheckId", "EntityKind", "EntityId", "FileId", "Code" },
                unique: true);
        }
    }
}

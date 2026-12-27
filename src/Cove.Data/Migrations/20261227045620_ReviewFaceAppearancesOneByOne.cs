using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReviewFaceAppearancesOneByOne : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Active",
                table: "face_assignment_findings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<float>(
                name: "Similarity",
                table: "face_assignment_findings",
                type: "real",
                nullable: false,
                defaultValue: 0f);

            migrationBuilder.CreateTable(
                name: "face_assignment_summaries",
                columns: table => new
                {
                    FaceId = table.Column<int>(type: "integer", nullable: false),
                    PerformerId = table.Column<int>(type: "integer", nullable: false),
                    Concern = table.Column<string>(type: "text", nullable: true),
                    ComparedCount = table.Column<int>(type: "integer", nullable: false),
                    HasReference = table.Column<bool>(type: "boolean", nullable: false),
                    ReferenceAppearanceId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_face_assignment_summaries", x => x.FaceId);
                    table.ForeignKey(
                        name: "FK_face_assignment_summaries_face_appearances_ReferenceAppeara~",
                        column: x => x.ReferenceAppearanceId,
                        principalTable: "face_appearances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_face_assignment_summaries_faces_FaceId",
                        column: x => x.FaceId,
                        principalTable: "faces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_face_assignment_summaries_performers_PerformerId",
                        column: x => x.PerformerId,
                        principalTable: "performers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // One row per appearance: the weak examples of a finding become rows of their own. The first review after
            // the upgrade adds the appearances that were never stored and corrects the figures.
            migrationBuilder.Sql("""
                UPDATE face_assignment_findings f SET "Similarity" = s."Similarity"
                FROM face_assignment_samples s
                WHERE s."FindingId" = f."Id" AND s."AppearanceId" = f."AppearanceId";

                INSERT INTO face_assignment_summaries ("FaceId", "PerformerId", "Concern", "ComparedCount", "HasReference", "ReferenceAppearanceId")
                SELECT DISTINCT ON (f."FaceId") f."FaceId", f."PerformerId", f."Concern", f."SampleCount", f."Concern" IS NOT NULL, f."ComparisonId"
                FROM face_assignment_findings f
                JOIN faces ON faces."Id" = f."FaceId"
                ORDER BY f."FaceId", (f."Concern" IS NOT DISTINCT FROM 'mixed') DESC, (f."Concern" IS NOT NULL) DESC, f."Id";

                INSERT INTO face_assignment_findings ("PerformerId", "FaceId", "AppearanceId", "EmbeddingId", "EmbeddingUpdatedAt",
                    "HostType", "HostId", "ComparisonId", "SupportingFiles", "Margin", "Similarity", "Active")
                SELECT f."PerformerId", f."FaceId", s."AppearanceId", s."EmbeddingId", s."EmbeddingUpdatedAt",
                    a."HostType", a."HostId", f."ComparisonId", 0, 0, s."Similarity", TRUE
                FROM face_assignment_samples s
                JOIN face_assignment_findings f ON f."Id" = s."FindingId"
                JOIN face_appearances a ON a."Id" = s."AppearanceId" AND a."FaceId" = f."FaceId"
                JOIN embeddings e ON e."Id" = s."EmbeddingId"
                WHERE s."Similarity" <= 0.25
                ON CONFLICT ("PerformerId", "AppearanceId") DO NOTHING;

                INSERT INTO face_assignment_confirmations ("FaceAssignmentFindingId", "KeptById")
                SELECT weak."Id", c."KeptById"
                FROM face_assignment_confirmations c
                JOIN face_assignment_findings f ON f."Id" = c."FaceAssignmentFindingId"
                JOIN face_assignment_samples s ON s."FindingId" = f."Id" AND s."Similarity" <= 0.25
                JOIN face_assignment_findings weak ON weak."PerformerId" = f."PerformerId" AND weak."AppearanceId" = s."AppearanceId"
                ON CONFLICT DO NOTHING;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_face_assignment_findings_face_appearances_ComparisonId",
                table: "face_assignment_findings");

            migrationBuilder.DropForeignKey(
                name: "FK_face_assignment_findings_face_appearances_OtherAppearanceId",
                table: "face_assignment_findings");

            migrationBuilder.DropForeignKey(
                name: "FK_face_assignment_findings_performers_OtherPerformerId",
                table: "face_assignment_findings");

            migrationBuilder.DropTable(
                name: "face_assignment_samples");

            migrationBuilder.DropIndex(
                name: "IX_face_assignment_findings_ComparisonId",
                table: "face_assignment_findings");

            migrationBuilder.DropColumn(
                name: "ComparisonId",
                table: "face_assignment_findings");

            migrationBuilder.DropColumn(
                name: "Concern",
                table: "face_assignment_findings");

            migrationBuilder.DropColumn(
                name: "FileCount",
                table: "face_assignment_findings");

            migrationBuilder.DropColumn(
                name: "SampleCount",
                table: "face_assignment_findings");

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_findings_FaceId_Similarity",
                table: "face_assignment_findings",
                columns: new[] { "FaceId", "Similarity" });

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_summaries_PerformerId",
                table: "face_assignment_summaries",
                column: "PerformerId");

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_summaries_ReferenceAppearanceId",
                table: "face_assignment_summaries",
                column: "ReferenceAppearanceId");

            migrationBuilder.AddForeignKey(
                name: "FK_face_assignment_findings_face_appearances_OtherAppearanceId",
                table: "face_assignment_findings",
                column: "OtherAppearanceId",
                principalTable: "face_appearances",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_face_assignment_findings_performers_OtherPerformerId",
                table: "face_assignment_findings",
                column: "OtherPerformerId",
                principalTable: "performers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_face_assignment_findings_face_appearances_OtherAppearanceId",
                table: "face_assignment_findings");

            migrationBuilder.DropForeignKey(
                name: "FK_face_assignment_findings_performers_OtherPerformerId",
                table: "face_assignment_findings");

            migrationBuilder.AddColumn<int>(
                name: "ComparisonId",
                table: "face_assignment_findings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Earlier versions need a reference and an alternative on every row they keep. The next review restores the rest.
            migrationBuilder.Sql("""
                UPDATE face_assignment_findings f SET "ComparisonId" = s."ReferenceAppearanceId"
                FROM face_assignment_summaries s
                WHERE s."FaceId" = f."FaceId" AND s."ReferenceAppearanceId" IS NOT NULL;

                DELETE FROM face_assignment_findings
                WHERE "ComparisonId" = 0 OR NOT "Active" OR "OtherPerformerId" IS NULL OR "OtherAppearanceId" IS NULL;
                """);

            migrationBuilder.DropTable(
                name: "face_assignment_summaries");

            migrationBuilder.DropIndex(
                name: "IX_face_assignment_findings_FaceId_Similarity",
                table: "face_assignment_findings");

            migrationBuilder.DropColumn(
                name: "Active",
                table: "face_assignment_findings");

            migrationBuilder.DropColumn(
                name: "Similarity",
                table: "face_assignment_findings");

            migrationBuilder.AddColumn<string>(
                name: "Concern",
                table: "face_assignment_findings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FileCount",
                table: "face_assignment_findings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "SampleCount",
                table: "face_assignment_findings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "face_assignment_samples",
                columns: table => new
                {
                    FindingId = table.Column<int>(type: "integer", nullable: false),
                    AppearanceId = table.Column<int>(type: "integer", nullable: false),
                    EmbeddingId = table.Column<int>(type: "integer", nullable: false),
                    EmbeddingUpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Similarity = table.Column<float>(type: "real", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_face_assignment_samples", x => new { x.FindingId, x.AppearanceId });
                    table.ForeignKey(
                        name: "FK_face_assignment_samples_face_assignment_findings_FindingId",
                        column: x => x.FindingId,
                        principalTable: "face_assignment_findings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_findings_ComparisonId",
                table: "face_assignment_findings",
                column: "ComparisonId");

            migrationBuilder.AddForeignKey(
                name: "FK_face_assignment_findings_face_appearances_ComparisonId",
                table: "face_assignment_findings",
                column: "ComparisonId",
                principalTable: "face_appearances",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_face_assignment_findings_face_appearances_OtherAppearanceId",
                table: "face_assignment_findings",
                column: "OtherAppearanceId",
                principalTable: "face_appearances",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_face_assignment_findings_performers_OtherPerformerId",
                table: "face_assignment_findings",
                column: "OtherPerformerId",
                principalTable: "performers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}

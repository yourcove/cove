using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFaceAssignmentFindings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "face_assignment_findings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PerformerId = table.Column<int>(type: "integer", nullable: false),
                    FaceId = table.Column<int>(type: "integer", nullable: false),
                    AppearanceId = table.Column<int>(type: "integer", nullable: false),
                    EmbeddingId = table.Column<int>(type: "integer", nullable: false),
                    EmbeddingUpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    HostType = table.Column<int>(type: "integer", nullable: false),
                    HostId = table.Column<int>(type: "integer", nullable: false),
                    ComparisonId = table.Column<int>(type: "integer", nullable: false),
                    OtherPerformerId = table.Column<int>(type: "integer", nullable: false),
                    OtherAppearanceId = table.Column<int>(type: "integer", nullable: false),
                    SupportingFiles = table.Column<int>(type: "integer", nullable: false),
                    Margin = table.Column<float>(type: "real", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_face_assignment_findings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_face_assignment_findings_embeddings_EmbeddingId",
                        column: x => x.EmbeddingId,
                        principalTable: "embeddings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_face_assignment_findings_face_appearances_AppearanceId",
                        column: x => x.AppearanceId,
                        principalTable: "face_appearances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_face_assignment_findings_face_appearances_ComparisonId",
                        column: x => x.ComparisonId,
                        principalTable: "face_appearances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_face_assignment_findings_face_appearances_OtherAppearanceId",
                        column: x => x.OtherAppearanceId,
                        principalTable: "face_appearances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_face_assignment_findings_performers_OtherPerformerId",
                        column: x => x.OtherPerformerId,
                        principalTable: "performers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_face_assignment_findings_performers_PerformerId",
                        column: x => x.PerformerId,
                        principalTable: "performers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "face_assignment_confirmations",
                columns: table => new
                {
                    FaceAssignmentFindingId = table.Column<int>(type: "integer", nullable: false),
                    KeptById = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_face_assignment_confirmations", x => new { x.FaceAssignmentFindingId, x.KeptById });
                    table.ForeignKey(
                        name: "FK_face_assignment_confirmations_face_assignment_findings_Face~",
                        column: x => x.FaceAssignmentFindingId,
                        principalTable: "face_assignment_findings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_face_assignment_confirmations_users_KeptById",
                        column: x => x.KeptById,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_confirmations_KeptById",
                table: "face_assignment_confirmations",
                column: "KeptById");

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_findings_AppearanceId",
                table: "face_assignment_findings",
                column: "AppearanceId");

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_findings_ComparisonId",
                table: "face_assignment_findings",
                column: "ComparisonId");

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_findings_EmbeddingId",
                table: "face_assignment_findings",
                column: "EmbeddingId");

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_findings_OtherAppearanceId",
                table: "face_assignment_findings",
                column: "OtherAppearanceId");

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_findings_OtherPerformerId",
                table: "face_assignment_findings",
                column: "OtherPerformerId");

            migrationBuilder.CreateIndex(
                name: "IX_face_assignment_findings_PerformerId_AppearanceId",
                table: "face_assignment_findings",
                columns: new[] { "PerformerId", "AppearanceId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "face_assignment_confirmations");

            migrationBuilder.DropTable(
                name: "face_assignment_findings");
        }
    }
}

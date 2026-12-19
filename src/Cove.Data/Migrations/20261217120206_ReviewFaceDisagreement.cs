using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReviewFaceDisagreement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "OtherPerformerId",
                table: "face_assignment_findings",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<int>(
                name: "OtherAppearanceId",
                table: "face_assignment_findings",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Earlier versions require a corroborated alternative on every finding.
            migrationBuilder.Sql("""DELETE FROM face_assignment_findings WHERE "OtherPerformerId" IS NULL""");
            migrationBuilder.DropTable(
                name: "face_assignment_samples");

            migrationBuilder.DropColumn(
                name: "Concern",
                table: "face_assignment_findings");

            migrationBuilder.DropColumn(
                name: "FileCount",
                table: "face_assignment_findings");

            migrationBuilder.DropColumn(
                name: "SampleCount",
                table: "face_assignment_findings");

            migrationBuilder.AlterColumn<int>(
                name: "OtherPerformerId",
                table: "face_assignment_findings",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "OtherAppearanceId",
                table: "face_assignment_findings",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}

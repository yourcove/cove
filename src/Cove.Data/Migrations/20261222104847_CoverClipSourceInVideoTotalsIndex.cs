using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class CoverClipSourceInVideoTotalsIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_videos_Id_totals",
                table: "videos");

            migrationBuilder.CreateIndex(
                name: "IX_videos_Id_totals",
                table: "videos",
                column: "Id")
                .Annotation("Npgsql:IndexInclude", new[] { "ParentVideoId", "MaxDuration", "MaxFileSize" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_videos_Id_totals",
                table: "videos");

            migrationBuilder.CreateIndex(
                name: "IX_videos_Id_totals",
                table: "videos",
                column: "Id")
                .Annotation("Npgsql:IndexInclude", new[] { "MaxDuration", "MaxFileSize" });
        }
    }
}

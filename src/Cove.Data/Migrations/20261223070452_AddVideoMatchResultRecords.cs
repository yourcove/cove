using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVideoMatchResultRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RecordsJson",
                table: "video_match_results",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RunOutcome",
                table: "video_match_results",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecordsJson",
                table: "video_match_results");

            migrationBuilder.DropColumn(
                name: "RunOutcome",
                table: "video_match_results");
        }
    }
}

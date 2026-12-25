using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVideoFileProbeMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProbeMetadata",
                table: "files",
                type: "jsonb",
                nullable: true);

            // A video file always carries the document. Version 0 marks every existing file as probed before
            // probe versions existed, so the next scan re-probes it. Rates of 1000 and above are container
            // timebases that older scanners stored as frame rates; 0 means unknown. The next scan corrects
            // every file it can read, but an incomplete download keeps its stored metadata, so it is cleared here.
            migrationBuilder.Sql("""
                UPDATE files
                SET "ProbeMetadata" = '{"ProbeVersion": 0}'::jsonb,
                    "FrameRate" = CASE WHEN "FrameRate" >= 1000 THEN 0 ELSE "FrameRate" END
                WHERE "FileType" = 'Video';
                """);

            // Sorting and filtering use the highest rate stored on the video. A clip uses the files of its parent.
            migrationBuilder.Sql("""
                UPDATE videos AS video
                SET "MaxFrameRate" = COALESCE(
                    (SELECT MAX(file."FrameRate") FROM files AS file
                     WHERE file."VideoId" = COALESCE(video."ParentVideoId", video."Id")), 0)
                WHERE video."MaxFrameRate" >= 1000;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProbeMetadata",
                table: "files");
        }
    }
}

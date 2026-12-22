using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddImageDisplayTitleIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The image list's title sort orders by the title or, for an untitled image, the file name in its
            // first path (ImageDisplayTitle.Key). An index serves it only for the identical expression, and each
            // direction has its own so that images with no name at all come last either way.
            migrationBuilder.Sql("""
                CREATE INDEX "IX_images_display_title" ON "images"
                    ((COALESCE(NULLIF("Title", ''), regexp_replace("MinPath", '^(?:.*#virtual/|(?!.*#virtual/).*[/\\])', '')) COLLATE cove_natural), "Id");
                """);
            migrationBuilder.Sql("""
                CREATE INDEX "IX_images_display_title_desc" ON "images"
                    ((COALESCE(NULLIF("Title", ''), regexp_replace("MinPath", '^(?:.*#virtual/|(?!.*#virtual/).*[/\\])', ''), '') COLLATE cove_natural), "Id");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_images_display_title_desc\";");
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_images_display_title\";");
        }
    }
}

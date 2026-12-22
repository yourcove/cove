using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class CoverImageDateSortIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A page deep in the image list skips every image before it. PostgreSQL can skip them in the index
            // alone only when the index also stores the column its expression reads; otherwise it visits the row
            // of each one. Databases that ran an earlier build of AddUndatedFirstDateIndexes have this index
            // without that column, so it is replaced.
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_images_Date_undated_first\";");
            migrationBuilder.Sql("CREATE INDEX \"IX_images_Date_undated_first\" ON \"images\" (COALESCE(\"Date\", '-infinity'::date), \"Id\") INCLUDE (\"Date\");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_images_Date_undated_first\";");
        }
    }
}

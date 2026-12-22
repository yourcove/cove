using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUndatedFirstDateIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Image, gallery and group date sorts treat undated rows as the oldest by ordering on
            // COALESCE(date, '-infinity'), as video date sorts do. No plain index can serve that key, so without
            // these PostgreSQL scans and sorts the whole table for every page. They serve the first page in both
            // directions.
            migrationBuilder.Sql("CREATE INDEX \"IX_images_Date_undated_first\" ON \"images\" (COALESCE(\"Date\", '-infinity'::date), \"Id\");");
            migrationBuilder.Sql("CREATE INDEX \"IX_galleries_Date_undated_first\" ON \"galleries\" (COALESCE(\"Date\", '-infinity'::date), \"Id\");");
            migrationBuilder.Sql("CREATE INDEX \"IX_groups_Date_undated_first\" ON \"groups\" (COALESCE(\"Date\", '-infinity'::date), \"Id\");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_groups_Date_undated_first\";");
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_galleries_Date_undated_first\";");
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_images_Date_undated_first\";");
        }
    }
}

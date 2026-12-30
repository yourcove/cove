using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cove.Data.Migrations;

// The item count stored on a dynamic group came from whoever opened it last, so it could tell every user about
// that person's activity. Cove now stores only counts that are the same for everyone. Which of the existing ones
// are is not known here, so clear them all; a group gets its count back the next time someone opens it.
[DbContext(typeof(CoveContext))]
[Migration("20261230090000_ClearSharedDynamicGroupCounts")]
public sealed class ClearSharedDynamicGroupCounts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""UPDATE groups SET "CachedItemCount" = NULL WHERE "CachedItemCount" IS NOT NULL;""");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The cleared counts are not kept; opening a group stores its count again.
    }
}

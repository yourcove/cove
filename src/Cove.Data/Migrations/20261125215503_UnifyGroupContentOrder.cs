using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class UnifyGroupContentOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A group's items and its sub-groups used to be numbered separately, both from 0, with the
            // sub-groups shown after the items. They now share one sequence, so a sub-group can sit
            // among the items. Moving every existing sub-group past its group's last item keeps each
            // group looking the way it did.
            migrationBuilder.Sql(
                """
                UPDATE group_relations AS relation
                SET "OrderIndex" = placed.next_index
                FROM (
                    SELECT
                        existing."ContainingGroupId",
                        existing."SubGroupId",
                        COALESCE((
                            SELECT MAX(item."OrderIndex") + 1
                            FROM group_items AS item
                            WHERE item."GroupId" = existing."ContainingGroupId"), 0)
                        + ROW_NUMBER() OVER (
                            PARTITION BY existing."ContainingGroupId"
                            ORDER BY existing."OrderIndex", existing."SubGroupId")
                        - 1 AS next_index
                    FROM group_relations AS existing
                ) AS placed
                WHERE relation."ContainingGroupId" = placed."ContainingGroupId"
                  AND relation."SubGroupId" = placed."SubGroupId";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the older code orders sub-groups among themselves, which these numbers still do.
        }
    }
}

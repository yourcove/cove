using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cove.Data.Migrations;

// A tag on a performer's occurrence is now also a tag of the video, image, audio or text it is in. Link the
// occurrence tags recorded before that, each with a 'performer-occurrence' record that tells the added link
// apart from one a person made. Occurrences of a performer who is no longer on the item are skipped. The items'
// TagIds columns and the affected tags' video and image counts are recomputed the way CoveContext does; tags
// keep no audio or text counts.
[DbContext(typeof(CoveContext))]
[Migration("20261223090000_LinkPerformerOccurrenceTagsToTheirItems")]
public sealed class LinkPerformerOccurrenceTagsToTheirItems : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TEMPORARY TABLE linked_occurrence_tags AS
            SELECT DISTINCT application."HostType", application."HostId", application."TagId"
            FROM tag_applications AS application
            WHERE application."ContextType" = 'performer'
              AND ((application."HostType" = 1
                    AND EXISTS (SELECT 1 FROM video_performers AS cast_link WHERE cast_link."VideoId" = application."HostId" AND cast_link."PerformerId" = application."ContextId")
                    AND NOT EXISTS (SELECT 1 FROM video_tags AS link WHERE link."VideoId" = application."HostId" AND link."TagId" = application."TagId"))
                OR (application."HostType" = 2
                    AND EXISTS (SELECT 1 FROM image_performers AS cast_link WHERE cast_link."ImageId" = application."HostId" AND cast_link."PerformerId" = application."ContextId")
                    AND NOT EXISTS (SELECT 1 FROM image_tags AS link WHERE link."ImageId" = application."HostId" AND link."TagId" = application."TagId"))
                OR (application."HostType" = 9
                    AND EXISTS (SELECT 1 FROM audio_performers AS cast_link WHERE cast_link."AudioId" = application."HostId" AND cast_link."PerformerId" = application."ContextId")
                    AND NOT EXISTS (SELECT 1 FROM audio_tags AS link WHERE link."AudioId" = application."HostId" AND link."TagId" = application."TagId"))
                OR (application."HostType" = 10
                    AND EXISTS (SELECT 1 FROM text_performers AS cast_link WHERE cast_link."TextDocumentId" = application."HostId" AND cast_link."PerformerId" = application."ContextId")
                    AND NOT EXISTS (SELECT 1 FROM text_tags AS link WHERE link."TextDocumentId" = application."HostId" AND link."TagId" = application."TagId")));

            INSERT INTO video_tags ("VideoId", "TagId") SELECT "HostId", "TagId" FROM linked_occurrence_tags WHERE "HostType" = 1;
            INSERT INTO image_tags ("ImageId", "TagId") SELECT "HostId", "TagId" FROM linked_occurrence_tags WHERE "HostType" = 2;
            INSERT INTO audio_tags ("AudioId", "TagId") SELECT "HostId", "TagId" FROM linked_occurrence_tags WHERE "HostType" = 9;
            INSERT INTO text_tags ("TextDocumentId", "TagId") SELECT "HostId", "TagId" FROM linked_occurrence_tags WHERE "HostType" = 10;

            INSERT INTO tag_applications ("HostType", "HostId", "TagId", "SourceKey", "SourceRunId", "ModelKey", "CreatedAt", "UpdatedAt")
            SELECT "HostType", "HostId", "TagId", 'performer-occurrence', '', '', now(), now()
            FROM linked_occurrence_tags
            ON CONFLICT DO NOTHING;

            UPDATE videos AS item
            SET "TagIds" = ARRAY(SELECT link."TagId" FROM video_tags AS link WHERE link."VideoId" = item."Id" ORDER BY link."TagId")
            WHERE item."Id" IN (SELECT "HostId" FROM linked_occurrence_tags WHERE "HostType" = 1);
            UPDATE images AS item
            SET "TagIds" = ARRAY(SELECT link."TagId" FROM image_tags AS link WHERE link."ImageId" = item."Id" ORDER BY link."TagId"),
                "TagCount" = (SELECT COUNT(*) FROM image_tags AS link WHERE link."ImageId" = item."Id")
            WHERE item."Id" IN (SELECT "HostId" FROM linked_occurrence_tags WHERE "HostType" = 2);
            UPDATE audios AS item
            SET "TagIds" = ARRAY(SELECT link."TagId" FROM audio_tags AS link WHERE link."AudioId" = item."Id" ORDER BY link."TagId")
            WHERE item."Id" IN (SELECT "HostId" FROM linked_occurrence_tags WHERE "HostType" = 9);
            UPDATE text_documents AS item
            SET "TagIds" = ARRAY(SELECT link."TagId" FROM text_tags AS link WHERE link."TextDocumentId" = item."Id" ORDER BY link."TagId")
            WHERE item."Id" IN (SELECT "HostId" FROM linked_occurrence_tags WHERE "HostType" = 10);

            UPDATE tags AS tag
            SET "ImageCount" = (SELECT COUNT(*) FROM image_tags AS link WHERE link."TagId" = tag."Id")
            WHERE tag."Id" IN (SELECT "TagId" FROM linked_occurrence_tags WHERE "HostType" = 2);

            UPDATE tags AS tag
            SET "VideoCount" = (
                SELECT COUNT(*)
                FROM (
                    SELECT link."VideoId"
                    FROM video_tags AS link
                    WHERE link."TagId" = tag."Id"
                    UNION
                    SELECT application."HostId"
                    FROM tag_applications AS application
                    WHERE application."HostType" = 1
                      AND application."TagId" = tag."Id"
                      AND application."ContextType" IS NULL
                      AND application."ContextId" IS NULL
                      AND ((tag."MinOccurrenceSec" IS NULL AND tag."MinOccurrencePercent" IS NULL)
                           OR (tag."MinOccurrenceSec" IS NOT NULL
                               AND application."TotalDurationSec" IS NOT NULL
                               AND application."TotalDurationSec" >= tag."MinOccurrenceSec")
                           OR (tag."MinOccurrencePercent" IS NOT NULL
                               AND application."TotalDurationSec" IS NOT NULL
                               AND application."HostDurationSec" IS NOT NULL
                               AND application."HostDurationSec" > 0
                               AND application."TotalDurationSec" * 100 / application."HostDurationSec" >= tag."MinOccurrencePercent"))
                ) AS host)
            WHERE tag."Id" IN (SELECT "TagId" FROM linked_occurrence_tags WHERE "HostType" = 1);

            DROP TABLE linked_occurrence_tags;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The links are ordinary tag links, and people may have come to rely on them, so they stay.
    }
}

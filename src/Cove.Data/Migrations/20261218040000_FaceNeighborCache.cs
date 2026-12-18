using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cove.Data.Migrations;

[DbContext(typeof(CoveContext))]
[Migration("20261218040000_FaceNeighborCache")]
public sealed class FaceNeighborCache : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE face_neighbor_cache (
                face_id integer NOT NULL REFERENCES faces("Id") ON DELETE CASCADE,
                source_id integer NOT NULL REFERENCES embeddings("Id") ON DELETE CASCADE,
                revision bigint NOT NULL,
                neighbors integer[] NOT NULL,
                PRIMARY KEY (source_id)
            );
            CREATE INDEX ix_face_neighbor_cache_face ON face_neighbor_cache(face_id);

            CREATE FUNCTION evict_face_neighbors() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                DELETE FROM face_neighbor_cache WHERE face_id = NEW."Id";
                RETURN NULL;
            END $$;
            CREATE TRIGGER evict_face_neighbors AFTER UPDATE OF "PerformerId", "Ignored", "MergedIntoFaceId" ON faces
                FOR EACH ROW WHEN (NEW."PerformerId" IS NOT NULL OR NEW."Ignored" OR NEW."MergedIntoFaceId" IS NOT NULL)
                EXECUTE FUNCTION evict_face_neighbors();

            -- A sequence can commit out of order. Advance the watermark transactionally so a reader
            -- can never acknowledge a change whose embedding is still invisible to its snapshot.
            CREATE TABLE face_neighbor_revision (singleton boolean PRIMARY KEY CHECK (singleton), revision bigint NOT NULL);
            INSERT INTO face_neighbor_revision VALUES (true, 0);
            CREATE TABLE face_neighbor_changes (revision bigint PRIMARY KEY, embedding_id integer NOT NULL);

            CREATE FUNCTION evict_changed_source() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                DELETE FROM face_neighbor_cache WHERE source_id = OLD."Id";
                RETURN NEW;
            END $$;
            CREATE TRIGGER evict_changed_source BEFORE UPDATE ON embeddings
                FOR EACH ROW WHEN (OLD."HostType" = 4 AND OLD."Modality" = 3)
                EXECUTE FUNCTION evict_changed_source();

            CREATE FUNCTION record_face_embedding_change() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE current_revision bigint;
            BEGIN
                INSERT INTO face_neighbor_revision VALUES (true, 1)
                ON CONFLICT (singleton) DO UPDATE SET revision = face_neighbor_revision.revision + 1
                RETURNING revision INTO current_revision;
                -- A re-key removes the old candidate and introduces another. Leave a gap
                -- so all earlier searches fall back to a full scan.
                IF TG_OP = 'UPDATE' AND NEW."Id" <> OLD."Id" THEN
                    DELETE FROM face_neighbor_changes;
                    RETURN NULL;
                END IF;
                INSERT INTO face_neighbor_changes VALUES (current_revision, COALESCE(NEW."Id", OLD."Id"));
                DELETE FROM face_neighbor_changes WHERE revision = current_revision - 4096;
                RETURN NULL;
            END $$;
            -- Serialize only the short journal flush at commit, not the import or merge itself.
            CREATE CONSTRAINT TRIGGER record_face_insert AFTER INSERT ON embeddings
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                WHEN (NEW."HostType" = 4 AND NEW."Modality" = 3)
                EXECUTE FUNCTION record_face_embedding_change();
            CREATE CONSTRAINT TRIGGER record_face_delete AFTER DELETE ON embeddings
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                WHEN (OLD."HostType" = 4 AND OLD."Modality" = 3)
                EXECUTE FUNCTION record_face_embedding_change();
            CREATE CONSTRAINT TRIGGER record_face_update AFTER UPDATE ON embeddings
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                WHEN ((OLD."HostType" = 4 AND OLD."Modality" = 3) OR (NEW."HostType" = 4 AND NEW."Modality" = 3))
                EXECUTE FUNCTION record_face_embedding_change();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER evict_changed_source ON embeddings;
            DROP FUNCTION evict_changed_source();
            DROP TRIGGER record_face_insert ON embeddings;
            DROP TRIGGER record_face_delete ON embeddings;
            DROP TRIGGER record_face_update ON embeddings;
            DROP FUNCTION record_face_embedding_change();
            DROP TABLE face_neighbor_changes, face_neighbor_revision;
            DROP TRIGGER evict_face_neighbors ON faces;
            DROP FUNCTION evict_face_neighbors();
            DROP TABLE face_neighbor_cache;
            """);
    }
}

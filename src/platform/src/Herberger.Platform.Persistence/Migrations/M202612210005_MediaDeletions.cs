using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Durable media deletion receipts and the objects discovered for each operation (FR-026).</summary>
[Migration(202612210005, "Media deletions")]
public sealed class M202612210005_MediaDeletions : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.media_deletion (
            id uuid PRIMARY KEY,
            video_id uuid NULL REFERENCES app.video (id),
            artifact_id uuid NULL,
            requested_by uuid NOT NULL REFERENCES app.member (id),
            requested_at timestamptz NOT NULL,
            status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'retrying', 'completed')),
            discovering boolean NOT NULL DEFAULT true,
            total_objects integer NOT NULL DEFAULT 0 CHECK (total_objects >= 0),
            remaining_objects integer NOT NULL DEFAULT 0 CHECK (remaining_objects BETWEEN 0 AND total_objects),
            completed_at timestamptz NULL,
            CHECK ((video_id IS NULL) <> (artifact_id IS NULL)),
            CHECK ((status = 'completed') = (completed_at IS NOT NULL)),
            CHECK (status <> 'completed' OR (NOT discovering AND remaining_objects = 0))
        );
        CREATE INDEX ix_media_deletion_open ON app.media_deletion (requested_at, id) WHERE completed_at IS NULL;

        CREATE TABLE app.media_deletion_object (
            media_deletion_id uuid NOT NULL REFERENCES app.media_deletion (id) ON DELETE CASCADE,
            object_key text NOT NULL,
            removed_at timestamptz NULL,
            PRIMARY KEY (media_deletion_id, object_key)
        );
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE app.media_deletion_object;
        DROP TABLE app.media_deletion;
        """);
}

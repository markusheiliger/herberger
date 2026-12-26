using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210015, "Discover and account for media cleanup in batches")]
public sealed class M202612210015_BoundedMediaCleanup : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.media_deletion
            ADD COLUMN discovering boolean NOT NULL DEFAULT false,
            ADD COLUMN remaining_objects integer NOT NULL DEFAULT 0;
        CREATE INDEX ix_media_deletion_discovering ON app.media_deletion (id) WHERE discovering;
        CREATE TABLE app.media_deletion_object (
            deletion_id uuid NOT NULL REFERENCES app.media_deletion (id),
            object_key text NOT NULL,
            pending boolean NOT NULL DEFAULT true,
            PRIMARY KEY (deletion_id, object_key)
        );
        CREATE INDEX ix_media_deletion_object_pending ON app.media_deletion_object (object_key, deletion_id) WHERE pending;
        CREATE INDEX ix_media_deletion_by_operation_pending ON app.media_deletion_object (deletion_id, object_key) WHERE pending;
        INSERT INTO app.media_deletion_object (deletion_id, object_key)
        SELECT id, unnest(pending_keys) FROM app.media_deletion;
        UPDATE app.media_deletion SET remaining_objects = cardinality(pending_keys);
        ALTER TABLE app.media_deletion DROP COLUMN pending_keys;

        ALTER TABLE app.artifact ADD COLUMN cleanup_deletion_id uuid REFERENCES app.media_deletion (id);
        ALTER TABLE app.upload_session ADD COLUMN cleanup_deletion_id uuid REFERENCES app.media_deletion (id);
        CREATE INDEX ix_artifact_cleanup_discovery ON app.artifact (cleanup_deletion_id, id) WHERE cleanup_deletion_id IS NOT NULL;
        CREATE INDEX ix_upload_cleanup_discovery ON app.upload_session (cleanup_deletion_id, id) WHERE cleanup_deletion_id IS NOT NULL;
        """);

    public override void Down() => Execute.Sql("""
        ALTER TABLE app.media_deletion ADD COLUMN pending_keys text[] NOT NULL DEFAULT ARRAY[]::text[];
        UPDATE app.media_deletion d
        SET pending_keys = ARRAY(SELECT o.object_key FROM app.media_deletion_object o WHERE o.deletion_id = d.id AND o.pending)
            || ARRAY(SELECT a.object_key FROM app.artifact a WHERE a.cleanup_deletion_id = d.id)
            || ARRAY(SELECT u.target_key FROM app.upload_session u WHERE u.cleanup_deletion_id = d.id);
        UPDATE app.media_deletion d SET pending_keys = ARRAY(SELECT DISTINCT unnest(d.pending_keys));
        UPDATE app.media_deletion SET total_objects = total_objects - remaining_objects + cardinality(pending_keys);
        INSERT INTO app.media_cleanup (object_key, not_before)
        SELECT unnest(pending_keys), now() FROM app.media_deletion ON CONFLICT (object_key) DO NOTHING;
        CREATE INDEX ix_media_deletion_pending ON app.media_deletion USING gin (pending_keys);
        ALTER TABLE app.artifact DROP COLUMN cleanup_deletion_id;
        ALTER TABLE app.upload_session DROP COLUMN cleanup_deletion_id;
        DROP TABLE app.media_deletion_object;
        ALTER TABLE app.media_deletion DROP COLUMN discovering, DROP COLUMN remaining_objects;
        """);
}

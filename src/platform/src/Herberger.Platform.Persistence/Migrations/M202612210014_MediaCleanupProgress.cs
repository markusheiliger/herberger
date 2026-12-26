using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210014, "Track Management media deletions")]
public sealed class M202612210014_MediaCleanupProgress : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.media_cleanup ADD COLUMN retrying boolean NOT NULL DEFAULT false;
        CREATE TABLE app.media_deletion (
            id uuid PRIMARY KEY,
            total_objects integer NOT NULL,
            pending_keys text[] NOT NULL
        );
        CREATE INDEX ix_media_deletion_pending ON app.media_deletion USING gin (pending_keys);
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE app.media_deletion;
        ALTER TABLE app.media_cleanup DROP COLUMN retrying;
        """);
}

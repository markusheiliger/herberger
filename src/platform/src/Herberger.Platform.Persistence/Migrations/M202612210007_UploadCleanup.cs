using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Tracks aborted uploads whose object-store cleanup has not been confirmed.</summary>
[Migration(202612210007, "UploadCleanup")]
public sealed class M202612210007_UploadCleanup : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.upload_session ADD COLUMN cleanup_pending boolean NOT NULL DEFAULT false;
        UPDATE app.upload_session SET cleanup_pending = true WHERE status = 'aborted';
        CREATE INDEX ix_upload_session_cleanup_pending ON app.upload_session (last_activity_at, id) WHERE cleanup_pending;
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ix_upload_session_cleanup_pending;
        ALTER TABLE app.upload_session DROP COLUMN cleanup_pending;
        """);
}

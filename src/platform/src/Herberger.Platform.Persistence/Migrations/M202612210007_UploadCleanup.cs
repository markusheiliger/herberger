using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Tracks aborted uploads whose multipart data still needs to be removed.</summary>
[Migration(202612210007, "Track pending multipart cleanup")]
public sealed class M202612210007_UploadCleanup : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.upload_session ADD COLUMN multipart_cleanup_pending boolean NOT NULL DEFAULT false;
        UPDATE app.upload_session SET multipart_cleanup_pending = true WHERE status = 'aborted';
        CREATE INDEX ix_upload_cleanup_pending ON app.upload_session (last_activity_at, id) WHERE multipart_cleanup_pending;
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ix_upload_cleanup_pending;
        ALTER TABLE app.upload_session DROP COLUMN multipart_cleanup_pending;
        """);
}

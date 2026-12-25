using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210011, "Durable multipart cleanup")]
public sealed class M202612210011_UploadCleanup : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.upload_session ADD COLUMN cleanup_due_at timestamptz;
        UPDATE app.upload_session SET cleanup_due_at = last_activity_at WHERE status = 'aborted';
        CREATE INDEX ix_upload_cleanup_due ON app.upload_session (cleanup_due_at, id) WHERE cleanup_due_at IS NOT NULL;
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ix_upload_cleanup_due;
        ALTER TABLE app.upload_session DROP COLUMN cleanup_due_at;
        """);
}

using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210011, "Prioritize upload cleanup that has failed fewer times")]
public sealed class M202612210011_UploadCleanupAttempts : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.upload_session ADD COLUMN cleanup_failures bigint NOT NULL DEFAULT 0;
        ALTER TABLE app.upload_creation ADD COLUMN cleanup_failures bigint NOT NULL DEFAULT 0;
        CREATE INDEX ix_upload_session_cleanup_priority ON app.upload_session (cleanup_failures, last_activity_at, id)
            WHERE status = 'open' OR multipart_cleanup_pending;
        CREATE INDEX ix_upload_creation_cleanup_priority ON app.upload_creation (cleanup_failures, created_at, id);
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ix_upload_creation_cleanup_priority, app.ix_upload_session_cleanup_priority;
        ALTER TABLE app.upload_creation DROP COLUMN cleanup_failures;
        ALTER TABLE app.upload_session DROP COLUMN cleanup_failures;
        """);
}

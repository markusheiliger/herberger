using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210013, "Reclaim unpublished Staff uploads")]
public sealed class M202612210013_UnpublishedArtifacts : Migration
{
    public override void Up() => Execute.Sql("""
        DROP INDEX app.ix_upload_cleanup_due;
        CREATE INDEX ix_upload_cleanup_due ON app.upload_session (cleanup_due_at, id)
            WHERE status = 'aborted' AND cleanup_due_at IS NOT NULL;
        CREATE INDEX ix_artifact_upload_check_due ON app.upload_session (cleanup_due_at, id)
            WHERE status = 'completed' AND owner_job_attempt_id IS NOT NULL AND cleanup_due_at IS NOT NULL;
        UPDATE app.upload_session SET cleanup_due_at = last_activity_at
        WHERE status = 'completed' AND owner_job_attempt_id IS NOT NULL;
        """);

    public override void Down() => Execute.Sql("""
        UPDATE app.upload_session SET cleanup_due_at = NULL WHERE status = 'completed' AND owner_job_attempt_id IS NOT NULL;
        DROP INDEX app.ix_artifact_upload_check_due;
        DROP INDEX app.ix_upload_cleanup_due;
        CREATE INDEX ix_upload_cleanup_due ON app.upload_session (cleanup_due_at, id) WHERE cleanup_due_at IS NOT NULL;
        """);
}

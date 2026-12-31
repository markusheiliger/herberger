using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Completes the processing schema without rewriting the existing processing and cleanup migrations.</summary>
[Migration(202612210007, "Staff settlement and attempt diagnostics")]
public sealed class M202612210007_StaffSettlement : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.staff_manager ADD COLUMN settlement_status text NULL
            CHECK (settlement_status IN ('pending', 'retrying', 'completed'));
        UPDATE app.staff_manager SET settlement_status = 'completed' WHERE status = 'revoked';
        ALTER TABLE app.staff_manager ADD CHECK ((status = 'revoked') = (settlement_status IS NOT NULL));
        CREATE INDEX ix_staff_manager_unsettled ON app.staff_manager (revoked_at, id)
            WHERE settlement_status IN ('pending', 'retrying');

        ALTER TABLE app.job_attempt
            ADD COLUMN trace_id text NOT NULL DEFAULT replace(gen_random_uuid()::text, '-', '')
                CHECK (trace_id ~ '^[0-9a-f]{32}$' AND trace_id <> repeat('0', 32)),
            ADD COLUMN first_progress_at timestamptz NULL,
            ADD COLUMN progress_report_count integer NOT NULL DEFAULT 0 CHECK (progress_report_count >= 0),
            ADD CONSTRAINT ck_job_attempt_log_max_size CHECK (log_size_bytes <= 10485760);
        UPDATE app.job_attempt SET first_progress_at = last_progress_at, progress_report_count = 1 WHERE last_progress_at IS NOT NULL;

        CREATE UNIQUE INDEX ux_upload_session_job_log ON app.upload_session (owner_job_attempt_id)
            WHERE purpose = 'artifact' AND content_type = 'text/plain; charset=utf-8';

        CREATE TABLE app.job_failure_recipient (
            job_id uuid NOT NULL REFERENCES app.job (id),
            member_id uuid NOT NULL REFERENCES app.member (id),
            captured_at timestamptz NOT NULL,
            enqueued_at timestamptz NULL,
            PRIMARY KEY (job_id, member_id)
        );
        CREATE INDEX ix_job_failure_recipient_pending ON app.job_failure_recipient (captured_at, job_id, member_id)
            WHERE enqueued_at IS NULL;

        ALTER TABLE app.media_deletion ADD CONSTRAINT fk_media_deletion_artifact
            FOREIGN KEY (artifact_id) REFERENCES app.artifact (id);
        """);

    public override void Down() => Execute.Sql("""
        ALTER TABLE app.media_deletion DROP CONSTRAINT fk_media_deletion_artifact;
        DROP TABLE app.job_failure_recipient;
        DROP INDEX app.ux_upload_session_job_log;
        ALTER TABLE app.job_attempt DROP CONSTRAINT ck_job_attempt_log_max_size,
            DROP COLUMN progress_report_count, DROP COLUMN first_progress_at, DROP COLUMN trace_id;
        ALTER TABLE app.staff_manager DROP COLUMN settlement_status;
        """);
}

using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Only the job log and attempt history schema needed for video cleanup in Phase 5.</summary>
[Migration(202612210006, "Attempt cleanup prerequisites")]
public sealed class M202612210006_AttemptCleanup : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.job_attempt
            ADD COLUMN log_object_key text NULL,
            ADD COLUMN log_size_bytes bigint NULL CHECK (log_size_bytes >= 0),
            ADD CHECK ((log_object_key IS NULL) = (log_size_bytes IS NULL));

        CREATE TABLE app.job_attempt_event (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            attempt_id uuid NOT NULL REFERENCES app.job_attempt (id) ON DELETE CASCADE,
            kind text NOT NULL CHECK (kind IN ('claimed', 'upload-started', 'upload-completed', 'expired', 'outcome')),
            occurred_at timestamptz NOT NULL,
            detail jsonb NULL
        );
        CREATE INDEX ix_job_attempt_event_attempt ON app.job_attempt_event (attempt_id, id);

        CREATE TABLE app.job_attempt_rejection (
            attempt_id uuid NOT NULL REFERENCES app.job_attempt (id) ON DELETE CASCADE,
            error_type text NOT NULL,
            count integer NOT NULL CHECK (count > 0),
            first_at timestamptz NOT NULL,
            last_at timestamptz NOT NULL CHECK (last_at >= first_at),
            PRIMARY KEY (attempt_id, error_type)
        );
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE app.job_attempt_rejection;
        DROP TABLE app.job_attempt_event;
        ALTER TABLE app.job_attempt DROP COLUMN log_size_bytes, DROP COLUMN log_object_key;
        """);
}

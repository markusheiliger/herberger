using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>
/// Staff Manager registrations, analyses, jobs, job attempts and artifacts (data-model.md), and the foreign key
/// from upload sessions to the job attempt that owns an artifact upload. Jobs also record <c>created_at</c> so
/// discovery can return the oldest jobs first with keyset paging.
/// </summary>
[Migration(202612210004, "Processing")]
public sealed class M202612210004_Processing : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.staff_manager (
            id uuid PRIMARY KEY,
            display_name text NOT NULL CHECK (char_length(display_name) BETWEEN 1 AND 120),
            contact_email citext NOT NULL CHECK (char_length(contact_email) BETWEEN 3 AND 254),
            secret_hash bytea NOT NULL UNIQUE,
            status text NOT NULL CHECK (status IN ('active', 'revoked')),
            registered_by uuid NOT NULL REFERENCES app.member (id),
            registered_at timestamptz NOT NULL,
            revoked_by uuid NULL REFERENCES app.member (id),
            revoked_at timestamptz NULL,
            last_seen_at timestamptz NULL,
            settlement_status text NULL CHECK (settlement_status IN ('pending', 'retrying', 'completed')),
            CHECK ((status = 'revoked') = (revoked_at IS NOT NULL)),
            CHECK ((status = 'revoked') = (settlement_status IS NOT NULL))
        );
        CREATE INDEX ix_staff_manager_registered ON app.staff_manager (registered_at, id);
        CREATE INDEX ix_staff_manager_unsettled ON app.staff_manager (revoked_at, id)
            WHERE settlement_status IN ('pending', 'retrying');

        CREATE TABLE app.analysis (
            id uuid PRIMARY KEY,
            video_id uuid NOT NULL REFERENCES app.video (id),
            requested_by uuid NOT NULL REFERENCES app.member (id),
            workflow_instance_id text NULL,
            stage text NOT NULL CHECK (stage IN ('waiting', 'detecting', 'rendering', 'completed', 'failed', 'withdrawn')),
            stage_changed_at timestamptz NOT NULL,
            failure_reason text NULL,
            created_at timestamptz NOT NULL,
            CHECK (stage <> 'failed' OR failure_reason IS NOT NULL)
        );
        CREATE INDEX ix_analysis_video ON app.analysis (video_id, created_at, id);
        CREATE INDEX ix_analysis_stage ON app.analysis (stage, created_at, id);

        CREATE TABLE app.job (
            id uuid PRIMARY KEY,
            analysis_id uuid NOT NULL REFERENCES app.analysis (id),
            kind text NOT NULL CHECK (kind IN ('detection', 'render')),
            required_cpu_cores numeric(6, 2) NOT NULL CHECK (required_cpu_cores > 0),
            required_memory_mib integer NOT NULL CHECK (required_memory_mib > 0),
            requires_gpu boolean NOT NULL,
            state text NOT NULL CHECK (state IN ('available', 'claimed', 'succeeded', 'failed', 'withdrawn')),
            attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count BETWEEN 0 AND max_attempts),
            max_attempts integer NOT NULL DEFAULT 3 CHECK (max_attempts = 3),
            failure_reason text NULL,
            created_at timestamptz NOT NULL,
            version integer NOT NULL DEFAULT 1,
            UNIQUE (analysis_id, kind)
        );
        CREATE INDEX ix_job_available ON app.job (created_at, id) WHERE state = 'available';

        CREATE TABLE app.job_attempt (
            id uuid PRIMARY KEY,
            job_id uuid NOT NULL REFERENCES app.job (id),
            attempt_number integer NOT NULL CHECK (attempt_number BETWEEN 1 AND 3),
            manager_id uuid NOT NULL REFERENCES app.staff_manager (id),
            credential_hash bytea NOT NULL UNIQUE,
            claimed_at timestamptz NOT NULL,
            last_progress_at timestamptz NULL,
            progress_percent smallint NULL CHECK (progress_percent BETWEEN 0 AND 100),
            ended_at timestamptz NULL,
            result text NULL CHECK (result IN ('succeeded', 'failed', 'expired', 'withdrawn')),
            failure_reason text NULL,
            outcome_payload jsonb NULL,
            UNIQUE (job_id, attempt_number),
            CHECK ((ended_at IS NULL) = (result IS NULL))
        );
        CREATE INDEX ix_job_attempt_open ON app.job_attempt (claimed_at) WHERE ended_at IS NULL;
        CREATE INDEX ix_job_attempt_manager ON app.job_attempt (manager_id, claimed_at, id);

        CREATE TABLE app.artifact (
            id uuid PRIMARY KEY,
            analysis_id uuid NOT NULL REFERENCES app.analysis (id),
            job_attempt_id uuid NOT NULL REFERENCES app.job_attempt (id),
            kind text NOT NULL CHECK (kind IN ('detection-results', 'overlay-video')),
            object_key text NOT NULL,
            content_type text NOT NULL,
            size_bytes bigint NOT NULL CHECK (size_bytes >= 0),
            created_at timestamptz NOT NULL,
            deleted_at timestamptz NULL,
            version integer NOT NULL DEFAULT 1,
            UNIQUE (analysis_id, kind)
        );

        ALTER TABLE app.upload_session
            ADD CONSTRAINT fk_upload_session_job_attempt
            FOREIGN KEY (owner_job_attempt_id) REFERENCES app.job_attempt (id);

        ALTER TABLE app.media_deletion
            ADD CONSTRAINT fk_media_deletion_artifact
            FOREIGN KEY (artifact_id) REFERENCES app.artifact (id);

        CREATE TABLE app.job_failure_recipient (
            job_id uuid NOT NULL REFERENCES app.job (id),
            member_id uuid NOT NULL REFERENCES app.member (id),
            captured_at timestamptz NOT NULL,
            enqueued_at timestamptz NULL,
            PRIMARY KEY (job_id, member_id)
        );
        CREATE INDEX ix_job_failure_recipient_pending ON app.job_failure_recipient (captured_at, job_id, member_id)
            WHERE enqueued_at IS NULL;
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE IF EXISTS app.job_failure_recipient;
        ALTER TABLE app.media_deletion DROP CONSTRAINT IF EXISTS fk_media_deletion_artifact;
        ALTER TABLE app.upload_session DROP CONSTRAINT IF EXISTS fk_upload_session_job_attempt;
        DROP TABLE IF EXISTS app.artifact;
        DROP TABLE IF EXISTS app.job_attempt;
        DROP TABLE IF EXISTS app.job;
        DROP TABLE IF EXISTS app.analysis;
        DROP TABLE IF EXISTS app.staff_manager;
        """);
}

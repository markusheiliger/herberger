using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>
/// Matches, upload sessions, videos and the Client's refresh tokens (data-model.md Match, Upload Session, Video,
/// Member Refresh Token). Upload sessions are owned by a member or a job attempt; the job attempt table arrives
/// with User Story 4, so that column has no foreign key yet.
/// </summary>
[Migration(202612210003, "Matches and media")]
public sealed class M202612210003_MatchesMedia : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.match (
            id uuid PRIMARY KEY,
            team_id uuid NOT NULL REFERENCES app.team (id),
            title text NOT NULL CHECK (char_length(title) BETWEEN 1 AND 200),
            kickoff_at timestamptz NULL,
            notes text NULL CHECK (notes IS NULL OR char_length(notes) <= 10000),
            archived_at timestamptz NULL,
            created_by uuid NOT NULL REFERENCES app.member (id),
            created_at timestamptz NOT NULL,
            version integer NOT NULL DEFAULT 1
        );
        CREATE INDEX ix_match_team ON app.match (team_id, created_at, id);

        CREATE TABLE app.upload_session (
            id uuid PRIMARY KEY,
            purpose text NOT NULL CHECK (purpose IN ('video', 'artifact')),
            owner_member_id uuid NULL REFERENCES app.member (id),
            owner_job_attempt_id uuid NULL,
            match_id uuid NULL REFERENCES app.match (id),
            file_name text NOT NULL CHECK (char_length(file_name) BETWEEN 1 AND 255),
            content_type text NOT NULL,
            target_key text NOT NULL,
            s3_upload_id text NOT NULL,
            declared_size bigint NOT NULL CHECK (declared_size > 0),
            part_size bigint NOT NULL CHECK (part_size > 0),
            part_count integer NOT NULL CHECK (part_count BETWEEN 1 AND 10000),
            status text NOT NULL CHECK (status IN ('open', 'completed', 'aborted')),
            result_id uuid NULL,
            created_at timestamptz NOT NULL,
            last_activity_at timestamptz NOT NULL,
            CHECK ((owner_member_id IS NULL) <> (owner_job_attempt_id IS NULL))
        );
        CREATE INDEX ix_upload_session_open ON app.upload_session (last_activity_at) WHERE status = 'open';

        CREATE TABLE app.upload_part (
            upload_session_id uuid NOT NULL REFERENCES app.upload_session (id) ON DELETE CASCADE,
            part_number integer NOT NULL CHECK (part_number BETWEEN 1 AND 10000),
            etag text NOT NULL,
            size_bytes bigint NOT NULL,
            received_at timestamptz NOT NULL,
            PRIMARY KEY (upload_session_id, part_number)
        );

        CREATE TABLE app.video (
            id uuid PRIMARY KEY,
            match_id uuid NOT NULL REFERENCES app.match (id),
            uploaded_by uuid NOT NULL REFERENCES app.member (id),
            original_file_name text NOT NULL,
            source_key text NOT NULL,
            playback_key text NULL,
            inspection_state text NOT NULL CHECK (inspection_state IN ('pending', 'accepted', 'rejected')),
            rejection_reason text NULL,
            container text NULL,
            video_codec text NULL,
            audio_codec text NULL,
            duration_ms bigint NULL,
            width integer NULL,
            height integer NULL,
            frame_rate double precision NULL,
            size_bytes bigint NOT NULL,
            created_at timestamptz NOT NULL,
            deleted_at timestamptz NULL,
            version integer NOT NULL DEFAULT 1,
            CHECK (inspection_state <> 'rejected' OR rejection_reason IS NOT NULL),
            CHECK (inspection_state <> 'accepted' OR playback_key IS NOT NULL)
        );
        CREATE INDEX ix_video_match ON app.video (match_id, created_at, id);
        CREATE INDEX ix_video_list ON app.video (created_at, id) WHERE deleted_at IS NULL;

        CREATE TABLE app.member_refresh_token (
            id uuid PRIMARY KEY,
            member_id uuid NOT NULL REFERENCES app.member (id),
            token_hash bytea NOT NULL UNIQUE,
            expires_at timestamptz NOT NULL,
            revoked_at timestamptz NULL,
            replaced_by uuid NULL REFERENCES app.member_refresh_token (id),
            created_at timestamptz NOT NULL
        );
        CREATE INDEX ix_member_refresh_token_active ON app.member_refresh_token (member_id) WHERE revoked_at IS NULL;
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE app.member_refresh_token;
        DROP TABLE app.video;
        DROP TABLE app.upload_part;
        DROP TABLE app.upload_session;
        DROP TABLE app.match;
        """);
}
